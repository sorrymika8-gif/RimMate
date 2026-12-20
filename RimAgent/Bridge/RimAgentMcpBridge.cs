using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Transport;

namespace RimAgentMcpBridge
{
    /// <summary>
    /// Zero-dependency native Windows (.NET Framework 4.x) always-online Stdio MCP bridge for RimAgent.
    ///
    /// Why this exists:
    /// Desktop AI harnesses (Antigravity, DeepSeek Harness, Codex) stay open longer than RimWorld.
    /// Connecting them directly via Streamable HTTP to RimWorld's 127.0.0.1:28080/mcp fails whenever
    /// the harness launches before the game or the game restarts (causing tool loss, permanent
    /// disconnect backoff exhaustion, or HTTP 502 via system proxies).
    ///
    /// This lightweight stdio bridge stays permanently healthy for the lifetime of the host harness:
    /// - Answers initialize, ping, tools/list, resources/list, prompts/list instantly even when RimWorld is closed.
    /// - Forwards tools/call (and fast live initialize/tools/list probes) to RimWorld's /mcp endpoint with
    ///   UseProxy = false (immune to Clash / WinINET system proxies) and short retries for reads only.
    /// - Returns clean MCP tool results if RimWorld is currently offline, never tearing down the MCP transport.
    /// </summary>
    internal static class Program
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object StdoutLock = new object();
        private static readonly object SessionLock = new object();
        private static readonly object[] StaticTools = McpToolCatalog.BuildToolsSchema();

        private static string _baseUrl = "http://127.0.0.1:28080";
        private static string _agentId = "default";
        private static string _mcpUrl = "";
        private static string _mcpSessionId = "";

        private static StreamWriter _stdout;
        private static HttpClient _http;
        private static CancellationTokenSource _shutdownCts = new CancellationTokenSource();

        public static int Main(string[] args)
        {
            ParseArgs(args);

            // Prevent .NET Framework's 350ms Expect: 100-continue stall against custom TcpListener server
            try
            {
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.DefaultConnectionLimit = 64;
                ServicePointManager.UseNagleAlgorithm = false;
            }
            catch { }

            try
            {
                Console.InputEncoding = Utf8NoBom;
                Console.OutputEncoding = Utf8NoBom;
            }
            catch { }

            var handler = new HttpClientHandler
            {
                UseProxy = false,
                Proxy = null,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.None,
            };
            _http = new HttpClient(handler);
            _http.Timeout = Timeout.InfiniteTimeSpan;

            StreamReader stdin = new StreamReader(Console.OpenStandardInput(), Utf8NoBom, false, 16384);
            _stdout = new StreamWriter(Console.OpenStandardOutput(), Utf8NoBom, 16384);
            _stdout.NewLine = "\n";
            _stdout.AutoFlush = true;

            try
            {
                string line;
                while ((line = stdin.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0) continue;
                    string captured = trimmed;
                    Task.Run(() => ProcessLineAsync(captured));
                }
            }
            catch (Exception ex)
            {
                WriteStderr("stdin loop terminated: " + ex.Message);
            }
            finally
            {
                try { _shutdownCts.Cancel(); } catch { }
                try { _http.Dispose(); } catch { }
            }

            return 0;
        }

        private static void ParseArgs(string[] args)
        {
            string envUrl = Environment.GetEnvironmentVariable("RIMAGENT_URL");
            if (!string.IsNullOrWhiteSpace(envUrl)) _baseUrl = envUrl.Trim();

            string envId = Environment.GetEnvironmentVariable("RIMAGENT_ID");
            if (!string.IsNullOrWhiteSpace(envId)) _agentId = envId.Trim();

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i] ?? "";
                    if ((a == "--url" || a == "-u") && i + 1 < args.Length)
                    {
                        _baseUrl = (args[++i] ?? "").Trim();
                    }
                    else if (a.StartsWith("--url=", StringComparison.OrdinalIgnoreCase))
                    {
                        _baseUrl = a.Substring(6).Trim();
                    }
                    else if ((a == "--agent-id" || a == "--agentId" || a == "-a") && i + 1 < args.Length)
                    {
                        _agentId = (args[++i] ?? "").Trim();
                    }
                    else if (a.StartsWith("--agent-id=", StringComparison.OrdinalIgnoreCase))
                    {
                        _agentId = a.Substring(11).Trim();
                    }
                    else if (a.StartsWith("--agentId=", StringComparison.OrdinalIgnoreCase))
                    {
                        _agentId = a.Substring(10).Trim();
                    }
                    else if (a == "--data-dir" && i + 1 < args.Length)
                    {
                        // Older managed integrations pass a cache directory. A
                        // character export cannot identify the currently bound pawn.
                        i++;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(_baseUrl)) _baseUrl = "http://127.0.0.1:28080";
            _baseUrl = _baseUrl.TrimEnd('/');
            if (_baseUrl.EndsWith("/mcp", StringComparison.OrdinalIgnoreCase))
                _baseUrl = _baseUrl.Substring(0, _baseUrl.Length - 4).TrimEnd('/');

            if (string.IsNullOrWhiteSpace(_agentId)) _agentId = "default";

            _mcpUrl = _baseUrl + "/mcp?agentId=" + Uri.EscapeDataString(_agentId);
        }

        private static async Task ProcessLineAsync(string rawLine)
        {
            object parsed;
            try
            {
                parsed = MiniJson.Parse(rawLine);
            }
            catch (Exception ex)
            {
                WriteJsonLine(BuildErrorResponse(null, -32700, "Parse error: " + ex.Message));
                return;
            }

            try
            {
                List<object> batch = parsed as List<object>;
                if (batch != null)
                {
                    var responses = new List<string>();
                    for (int i = 0; i < batch.Count; i++)
                    {
                        Dictionary<string, object> item = batch[i] as Dictionary<string, object>;
                        if (item == null) continue;
                        string resp = await HandleMessageAsync(item, MiniJson.Serialize(item)).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(resp)) responses.Add(resp);
                    }
                    if (responses.Count > 0)
                        WriteRawLine("[" + string.Join(",", responses.ToArray()) + "]");
                    return;
                }

                Dictionary<string, object> msg = parsed as Dictionary<string, object>;
                if (msg == null)
                {
                    WriteJsonLine(BuildErrorResponse(null, -32600, "Invalid JSON-RPC request"));
                    return;
                }

                string singleResp = await HandleMessageAsync(msg, rawLine).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(singleResp))
                    WriteRawLine(singleResp);
            }
            catch (Exception ex)
            {
                WriteStderr("ProcessLineAsync unexpected error: " + ex.Message);
            }
        }

        private static async Task<string> HandleMessageAsync(Dictionary<string, object> msg, string rawMessageJson)
        {
            object idObj;
            bool hasId = msg.TryGetValue("id", out idObj) && idObj != null;
            string method = GetStr(msg, "method", "");

            // Notification (no id) -> no response on stdio
            if (!hasId) return null;

            Dictionary<string, object> paramsDict = GetDict(msg, "params");

            if (method == "ping")
            {
                return MiniJson.Serialize(BuildOkResponse(idObj, new Dictionary<string, object>()));
            }

            if (method == "resources/list")
            {
                var r = new Dictionary<string, object>();
                r["resources"] = new object[0];
                return MiniJson.Serialize(BuildOkResponse(idObj, r));
            }

            if (method == "resources/templates/list")
            {
                var r = new Dictionary<string, object>();
                r["resourceTemplates"] = new object[0];
                return MiniJson.Serialize(BuildOkResponse(idObj, r));
            }

            if (method == "prompts/list")
            {
                var r = new Dictionary<string, object>();
                r["prompts"] = new object[0];
                return MiniJson.Serialize(BuildOkResponse(idObj, r));
            }

            if (method == "initialize")
            {
                // Prefer the current game instructions, even if this bridge predates a game update.
                string upstream = await TryForwardQuickAsync(rawMessageJson, 250).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(upstream))
                    return upstream;

                string clientProto = GetStr(paramsDict, "protocolVersion", "2025-03-26");
                if (string.IsNullOrWhiteSpace(clientProto)) clientProto = "2025-03-26";

                var caps = new Dictionary<string, object>();
                caps["tools"] = new Dictionary<string, object>();

                var serverInfo = new Dictionary<string, object>();
                serverInfo["name"] = McpToolCatalog.ServerName;
                serverInfo["version"] = McpToolCatalog.ServerVersion;

                var result = new Dictionary<string, object>();
                result["protocolVersion"] = clientProto;
                result["capabilities"] = caps;
                result["serverInfo"] = serverInfo;
                result["instructions"] = McpToolCatalog.BaseInstructions;
                return MiniJson.Serialize(BuildOkResponse(idObj, result));
            }

            if (method == "tools/list")
            {
                // Fast probe to live RimWorld (250ms; loopback responds in <5ms when online); fall back instantly to compiled shared schema
                string upstream = await TryForwardQuickAsync(rawMessageJson, 250).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(upstream))
                    return upstream;

                var result = new Dictionary<string, object>();
                result["tools"] = StaticTools;
                return MiniJson.Serialize(BuildOkResponse(idObj, result));
            }

            if (method == "tools/call")
            {
                return await HandleToolCallAsync(idObj, paramsDict, rawMessageJson).ConfigureAwait(false);
            }

            return MiniJson.Serialize(BuildErrorResponse(idObj, -32601, "Method not found: " + method));
        }

        private static async Task<string> HandleToolCallAsync(object idObj, Dictionary<string, object> paramsDict, string rawMessageJson)
        {
            string toolName = GetStr(paramsDict, "name", "");
            Dictionary<string, object> argsDict = GetDict(paramsDict, "arguments");
            string callAgentId = GetStr(argsDict, "agentId", _agentId);
            if (string.IsNullOrWhiteSpace(callAgentId)) callAgentId = _agentId;

            bool isWait = string.Equals(toolName, "rimagent_wait_for_event", StringComparison.Ordinal);
            bool isHealth = string.Equals(toolName, "rimagent_health", StringComparison.Ordinal);
            bool readOnly = IsReadOnlyTool(toolName);

            int timeoutMs = 35000;
            int waitSec = 60;
            if (isWait)
            {
                waitSec = Math.Max(0, Math.Min(int.MaxValue / 1000, GetInt(argsDict, "timeoutSec", 60)));
                timeoutMs = (int)Math.Min(int.MaxValue, (waitSec + 30L) * 1000L);
            }
            else if (isHealth)
            {
                timeoutMs = 8000;
            }

            // A lost reply does not mean a write failed. Even a read-only wait
            // drains the event queue, so it should not silently start over.
            int[] retryDelaysMs = !readOnly || isWait
                ? new int[] { 0 }
                : isHealth
                    ? new int[] { 0, 200 }
                    : new int[] { 0, 250, 600 };

            string lastErr = "RimWorld (RimAgent) is not reachable on " + _baseUrl;

            for (int attempt = 0; attempt < retryDelaysMs.Length; attempt++)
            {
                if (_shutdownCts.IsCancellationRequested) break;
                if (retryDelaysMs[attempt] > 0)
                {
                    try { await Task.Delay(retryDelaysMs[attempt], _shutdownCts.Token).ConfigureAwait(false); }
                    catch { break; }
                }

                Stopwatch sw = Stopwatch.StartNew();
                ForwardResult res = await PostUpstreamAsync(rawMessageJson, timeoutMs).ConfigureAwait(false);
                sw.Stop();

                if (res.Success && IsToolReply(res.JsonLine, idObj))
                {
                    return res.JsonLine;
                }

                lastErr = res.Success ? "invalid or mismatched MCP response" : res.Error ?? lastErr;

                // If rimagent_wait_for_event dropped after already waiting > 1.2s, the upstream connection was interrupted; don't retry
                if (isWait && sw.ElapsedMilliseconds > 1200)
                {
                    var waitOffline = new Dictionary<string, object>();
                    waitOffline["triggered"] = false;
                    waitOffline["disconnected"] = true;
                    waitOffline["reachable"] = false;
                    waitOffline["rimworldRunning"] = null;
                    waitOffline["inGame"] = null;
                    waitOffline["agentId"] = callAgentId;
                    waitOffline["timeoutSec"] = waitSec;
                    waitOffline["transport"] = "stdio-bridge";
                    waitOffline["reason"] = "RimWorld connection closed while waiting for events (" + lastErr + ").";
                    return MiniJson.Serialize(BuildToolTextResult(idObj, waitOffline, isError: false));
                }

                // Only retry on transport / transient 502/503/504 / stale session errors
                if (!res.Retryable) break;
            }

            // Never break the stdio MCP transport when RimWorld is closed: return a clean structured tool result
            if (isHealth)
            {
                var healthOffline = new Dictionary<string, object>();
                healthOffline["ok"] = false;
                healthOffline["name"] = "RimAgent";
                healthOffline["version"] = McpToolCatalog.ServerVersion;
                healthOffline["transport"] = "stdio-bridge";
                healthOffline["reachable"] = false;
                healthOffline["rimworldRunning"] = null;
                healthOffline["inGame"] = null;
                healthOffline["upstreamUrl"] = _mcpUrl;
                healthOffline["mcpAgentId"] = callAgentId;
                healthOffline["error"] = "No valid RimAgent reply on " + _baseUrl + " (" + lastErr + ").";
                return MiniJson.Serialize(BuildToolTextResult(idObj, healthOffline, isError: false));
            }

            if (isWait)
            {
                var waitOffline = new Dictionary<string, object>();
                waitOffline["triggered"] = false;
                waitOffline["disconnected"] = true;
                waitOffline["reachable"] = false;
                waitOffline["rimworldRunning"] = null;
                waitOffline["inGame"] = null;
                waitOffline["agentId"] = callAgentId;
                waitOffline["timeoutSec"] = waitSec;
                waitOffline["transport"] = "stdio-bridge";
                waitOffline["reason"] = "No valid RimAgent reply on " + _baseUrl + " (" + lastErr + ").";
                return MiniJson.Serialize(BuildToolTextResult(idObj, waitOffline, isError: false));
            }

            var offlinePayload = new Dictionary<string, object>();
            offlinePayload["ok"] = false;
            offlinePayload["tool"] = toolName;
            offlinePayload["upstreamUrl"] = _mcpUrl;
            if (!readOnly)
            {
                offlinePayload["outcomeUnknown"] = true;
                offlinePayload["agentId"] = callAgentId;
                offlinePayload["error"] = "No confirmed reply for " + toolName + " (" + lastErr +
                    "). The action may already have run. Check the game state or chat history before retrying. The bridge did not resend it.";
                return MiniJson.Serialize(BuildToolTextResult(idObj, offlinePayload, isError: true));
            }
            offlinePayload["reachable"] = false;
            offlinePayload["rimworldRunning"] = null;
            offlinePayload["inGame"] = null;
            offlinePayload["error"] = "RimWorld (RimAgent) is not reachable on " + _baseUrl + " yet (" + lastErr + "). Check the configured endpoint and game connection.";
            return MiniJson.Serialize(BuildToolTextResult(idObj, offlinePayload, isError: true));
        }

        private static bool IsReadOnlyTool(string name)
        {
            foreach (Dictionary<string, object> tool in StaticTools)
            {
                if (GetStr(tool, "name", "") != name) continue;
                var annotations = GetDict(tool, "annotations");
                object flag;
                return annotations != null && annotations.TryGetValue("readOnlyHint", out flag) && true.Equals(flag);
            }
            return false;
        }

        private static bool IsToolReply(string json, object id)
        {
            try
            {
                var response = MiniJson.Parse(json) as Dictionary<string, object>;
                object actualId;
                return response != null && response.TryGetValue("id", out actualId) && object.Equals(id, actualId) &&
                    (GetDict(response, "result") != null || GetDict(response, "error") != null);
            }
            catch (FormatException) { return false; }
            catch (OverflowException) { return false; }
        }

        private sealed class ForwardResult
        {
            public bool Success;
            public bool Retryable;
            public string JsonLine;
            public string Error;
        }

        private static async Task<string> TryForwardQuickAsync(string rawMessageJson, int timeoutMs)
        {
            ForwardResult res = await PostUpstreamAsync(rawMessageJson, timeoutMs).ConfigureAwait(false);
            return (res.Success && !string.IsNullOrEmpty(res.JsonLine)) ? res.JsonLine : null;
        }

        private static async Task<ForwardResult> PostUpstreamAsync(string rawMessageJson, int timeoutMs)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token))
            {
                cts.CancelAfter(timeoutMs);
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Post, _mcpUrl))
                    {
                        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                        req.Headers.TryAddWithoutValidation("X-RimAgent-Id", _agentId);
                        req.Headers.ConnectionClose = true;

                        string sid;
                        lock (SessionLock) sid = _mcpSessionId;
                        if (!string.IsNullOrEmpty(sid))
                            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sid);

                        req.Content = new ByteArrayContent(Utf8NoBom.GetBytes(rawMessageJson));
                        req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=utf-8");

                        using (HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                        {
                            IEnumerable<string> sidVals;
                            if (resp.Headers.TryGetValues("Mcp-Session-Id", out sidVals))
                            {
                                foreach (string v in sidVals)
                                {
                                    if (!string.IsNullOrWhiteSpace(v))
                                    {
                                        lock (SessionLock) _mcpSessionId = v.Trim();
                                        break;
                                    }
                                }
                            }

                            int code = (int)resp.StatusCode;
                            byte[] bodyBytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            string body = bodyBytes != null && bodyBytes.Length > 0
                                ? Utf8NoBom.GetString(bodyBytes).Trim()
                                : "";

                            if (code == 404 || code == 410)
                            {
                                lock (SessionLock) _mcpSessionId = "";
                                return new ForwardResult { Success = false, Retryable = true, Error = "HTTP " + code };
                            }

                            if (code == 200 && body.Length > 0 && (body[0] == '{' || body[0] == '['))
                            {
                                return new ForwardResult { Success = true, JsonLine = CompactJsonSingleLine(body) };
                            }

                            bool retryable = code >= 500 || code == 408 || code == 429;
                            return new ForwardResult
                            {
                                Success = false,
                                Retryable = retryable,
                                Error = "HTTP " + code + (body.Length > 0 ? ": " + body.Substring(0, Math.Min(160, body.Length)) : "")
                            };
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return new ForwardResult
                    {
                        Success = false,
                        Retryable = !_shutdownCts.IsCancellationRequested,
                        Error = "upstream timeout (" + timeoutMs + "ms)"
                    };
                }
                catch (Exception ex)
                {
                    string msg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                    return new ForwardResult
                    {
                        Success = false,
                        Retryable = true,
                        Error = msg
                    };
                }
            }
        }

        private static Dictionary<string, object> BuildOkResponse(object idObj, object result)
        {
            var resp = new Dictionary<string, object>();
            resp["jsonrpc"] = "2.0";
            resp["id"] = idObj;
            resp["result"] = result;
            return resp;
        }

        private static Dictionary<string, object> BuildErrorResponse(object idObj, int code, string message)
        {
            var err = new Dictionary<string, object>();
            err["code"] = code;
            err["message"] = message ?? "Unknown error";

            var resp = new Dictionary<string, object>();
            resp["jsonrpc"] = "2.0";
            resp["id"] = idObj;
            resp["error"] = err;
            return resp;
        }

        private static Dictionary<string, object> BuildToolTextResult(object idObj, object payloadObj, bool isError)
        {
            string textPayload = MiniJson.Serialize(payloadObj);
            var item = new Dictionary<string, object>();
            item["type"] = "text";
            item["text"] = textPayload;

            var result = new Dictionary<string, object>();
            result["content"] = new object[] { item };
            if (isError) result["isError"] = true;
            return BuildOkResponse(idObj, result);
        }

        private static void WriteJsonLine(object obj)
        {
            WriteRawLine(MiniJson.Serialize(obj));
        }

        private static void WriteRawLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (StdoutLock)
            {
                _stdout.WriteLine(line);
                _stdout.Flush();
            }
        }

        private static void WriteStderr(string msg)
        {
            try { Console.Error.WriteLine("[RimAgentMcp] " + msg); } catch { }
        }

        private static string CompactJsonSingleLine(string json)
        {
            if (string.IsNullOrEmpty(json)) return "";
            bool hasLineBreak = json.IndexOf('\n') >= 0 || json.IndexOf('\r') >= 0;
            if (!hasLineBreak) return json;

            var sb = new StringBuilder(json.Length);
            bool inStr = false;
            bool escaped = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr)
                {
                    if (escaped)
                    {
                        sb.Append(c);
                        escaped = false;
                    }
                    else if (c == '\\')
                    {
                        sb.Append(c);
                        escaped = true;
                    }
                    else if (c == '"')
                    {
                        sb.Append(c);
                        inStr = false;
                    }
                    else if (c == '\r')
                    {
                        sb.Append("\\r");
                    }
                    else if (c == '\n')
                    {
                        sb.Append("\\n");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                else
                {
                    if (c == '"')
                    {
                        sb.Append(c);
                        inStr = true;
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        // drop raw line breaks outside strings
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }
            return sb.ToString();
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v)) return v as Dictionary<string, object>;
            return null;
        }

        private static string GetStr(Dictionary<string, object> d, string key, string fallback)
        {
            if (d == null) return fallback;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return fallback;
            string s = v as string;
            return s != null ? s : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static int GetInt(Dictionary<string, object> d, string key, int fallback)
        {
            if (d == null) return fallback;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return fallback;
            if (v is int) return (int)v;
            if (v is long) return (int)(long)v;
            if (v is double) return (int)Math.Round((double)v);
            int parsed;
            if (int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out parsed)) return parsed;
            return fallback;
        }
    }

    /// <summary>
    /// Minimal strict RFC 8259 JSON parser & single-line serializer (C# 5, zero dependencies).
    /// </summary>
    internal static class MiniJson
    {
        public static object Parse(string json)
        {
            if (json == null) return null;
            var p = new Parser(json);
            object val = p.ParseValue();
            return val;
        }

        public static string Serialize(object obj)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, obj);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object val)
        {
            if (val == null)
            {
                sb.Append("null");
                return;
            }

            string s = val as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }

            if (val is bool)
            {
                sb.Append((bool)val ? "true" : "false");
                return;
            }

            if (val is int || val is long || val is short || val is byte || val is uint || val is ulong)
            {
                sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                return;
            }

            if (val is double || val is float || val is decimal)
            {
                double d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            IDictionary dict = val as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry de in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(de.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    WriteValue(sb, de.Value);
                }
                sb.Append('}');
                return;
            }

            IEnumerable seq = val as IEnumerable;
            if (seq != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in seq)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item);
                }
                sb.Append(']');
                return;
            }

            WriteString(sb, Convert.ToString(val, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            if (s != null)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20)
                            {
                                sb.Append("\\u");
                                sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            }
                            else
                            {
                                sb.Append(c);
                            }
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s)
            {
                _s = s;
                _i = 0;
            }

            public object ParseValue()
            {
                SkipWs();
                if (_i >= _s.Length) throw new FormatException("Unexpected end of JSON");
                char c = _s[_i];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't') { Expect("true"); return true; }
                if (c == 'f') { Expect("false"); return false; }
                if (c == 'n') { Expect("null"); return null; }
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                throw new FormatException("Unexpected character '" + c + "' at " + _i);
            }

            private Dictionary<string, object> ParseObject()
            {
                var d = new Dictionary<string, object>();
                _i++; // '{'
                SkipWs();
                if (_i < _s.Length && _s[_i] == '}') { _i++; return d; }

                while (true)
                {
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != '"')
                        throw new FormatException("Expected property name at " + _i);
                    string key = ParseString();
                    SkipWs();
                    if (_i >= _s.Length || _s[_i] != ':')
                        throw new FormatException("Expected ':' at " + _i);
                    _i++;
                    d[key] = ParseValue();
                    SkipWs();
                    if (_i >= _s.Length) throw new FormatException("Unterminated object");
                    if (_s[_i] == '}') { _i++; return d; }
                    if (_s[_i] != ',') throw new FormatException("Expected ',' or '}' at " + _i);
                    _i++;
                }
            }

            private List<object> ParseArray()
            {
                var list = new List<object>();
                _i++; // '['
                SkipWs();
                if (_i < _s.Length && _s[_i] == ']') { _i++; return list; }

                while (true)
                {
                    list.Add(ParseValue());
                    SkipWs();
                    if (_i >= _s.Length) throw new FormatException("Unterminated array");
                    if (_s[_i] == ']') { _i++; return list; }
                    if (_s[_i] != ',') throw new FormatException("Expected ',' or ']' at " + _i);
                    _i++;
                }
            }

            private string ParseString()
            {
                _i++; // '"'
                var sb = new StringBuilder();
                while (_i < _s.Length)
                {
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (_i >= _s.Length) throw new FormatException("Unterminated escape");
                        char e = _s[_i++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_i + 4 > _s.Length) throw new FormatException("Invalid \\u escape");
                                int code = int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                                _i += 4;
                                sb.Append((char)code);
                                break;
                            default:
                                sb.Append(e);
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("Unterminated string");
            }

            private object ParseNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                bool isFloat = false;
                if (_i < _s.Length && _s[_i] == '.')
                {
                    isFloat = true;
                    _i++;
                    while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                }
                if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
                {
                    isFloat = true;
                    _i++;
                    if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                    while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                }

                string token = _s.Substring(start, _i - start);
                if (!isFloat)
                {
                    long l;
                    if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                        return l;
                }
                return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            private void Expect(string lit)
            {
                if (_i + lit.Length > _s.Length || string.CompareOrdinal(_s, _i, lit, 0, lit.Length) != 0)
                    throw new FormatException("Expected '" + lit + "' at " + _i);
                _i += lit.Length;
            }

            private void SkipWs()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _i++;
                    else break;
                }
            }
        }
    }
}
