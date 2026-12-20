using System;
using System.Collections.Generic;

namespace RimAgent.Harness
{
    // Per load. A desktop acknowledgement preserves conversation identity; only
    // traffic from the actual agent confirms that the game is reachable.
    internal sealed class HarnessConnections
    {
        private sealed class Attempt
        {
            public int Retries;
            public long Due;
            public bool Confirmed;
            public bool TimedOut;
            public long[] Delays;
            public Wake Request;
        }

        private readonly Dictionary<string, Attempt> attempts = new Dictionary<string, Attempt>(StringComparer.OrdinalIgnoreCase);
        internal sealed class Wake
        {
            public string Id = Guid.NewGuid().ToString("N");
            public string Reason;
            public string AgentId;
            public bool Manual;
            public bool Delivered;
        }

        private sealed class Pending
        {
            public long Seq;
            public long Last = -1;
            public string Reason;
            public string AgentId;
        }

        private readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>(StringComparer.OrdinalIgnoreCase);

        public void Suggest(string id, string agentId, long seq, string reason)
        {
            lock (attempts)
            {
                if (!pending.TryGetValue(id, out var item)) pending[id] = item = new Pending();
                if (seq <= item.Seq) return;
                item.Seq = seq;
                item.AgentId = agentId;
                item.Reason = reason;
            }
        }

        public string Take(string id, string agentId, long now, int cooldownSeconds)
        {
            lock (attempts)
            {
                if (!pending.TryGetValue(id, out var item) || item.Reason == null) return null;
                if (item.Last >= 0 && now - item.Last < Math.Max(0, cooldownSeconds) * 1000L) return null;
                string reason = item.Reason;
                item.Reason = null;
                if (item.AgentId != agentId) return null;
                item.Last = now;
                return reason;
            }
        }

        public void Stop(string id)
        {
            lock (attempts)
            {
                pending.Remove(id);
                attempts.Remove(id);
            }
        }

        public Wake Current(string id)
        {
            lock (attempts)
                return attempts.TryGetValue(id, out var a) && !a.TimedOut ? a.Request : null;
        }

        public void Acknowledge(string id, string wakeId)
        {
            lock (attempts)
            {
                if (attempts.TryGetValue(id, out var a) && a.Request?.Id == wakeId && !string.IsNullOrEmpty(wakeId))
                    a.Request.Delivered = true;
            }
        }

        public void Begin(string id, long now, string retrySeconds = "30,60,120", Wake request = null)
        {
            var delays = new List<long>();
            foreach (string token in (retrySeconds ?? "").Split(',', '，', ' '))
                if (int.TryParse(token, out int seconds) && seconds > 0) delays.Add(seconds * 1000L);
            lock (attempts)
                attempts[id] = new Attempt { Request = request, Delays = delays.ToArray(),
                    Due = now + (delays.Count > 0 ? delays[0] : 120000L) };
        }

        public string State(string id, bool online)
        {
            if (online) return "connected";
            lock (attempts)
            {
                if (!attempts.TryGetValue(id, out var a)) return "idle";
                if (a.Confirmed) return "offline";
                return a.TimedOut ? "unconfirmed" : "connecting";
            }
        }

        // Called from the frame loop, not from a game tick or desktop callback.
        // A positive result requests one retry. -1 signals the final timeout once.
        public int Poll(string id, bool online, long now, bool reconnect = false)
        {
            lock (attempts)
            {
                if (!attempts.TryGetValue(id, out var a)) return 0;
                if (online)
                {
                    a.Confirmed = true;
                    return 0;
                }
                if (a.Confirmed)
                {
                    if (!reconnect || a.Delays.Length == 0) return 0;
                    a.Confirmed = a.TimedOut = false;
                    a.Retries = 0;
                    a.Due = now + a.Delays[0];
                    a.Request = new Wake { Reason = "断线重连", AgentId = a.Request?.AgentId };
                    return 0;
                }
                if (a.TimedOut || now < a.Due) return 0;
                if (a.Retries == a.Delays.Length)
                {
                    a.TimedOut = true;
                    return -1;
                }
                a.Retries++;
                a.Due = now + (a.Retries < a.Delays.Length ? a.Delays[a.Retries] : a.Delays[^1]);
                return a.Retries;
            }
        }
    }
}
