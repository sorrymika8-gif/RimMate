using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Verse;

namespace RimAgent.Core
{
    internal static class MainThreadDispatcher
    {
        private static readonly ConcurrentQueue<Action> Queue = new ConcurrentQueue<Action>();
        private static int mainThreadId = -1;

        public static void CaptureMainThread()
        {
            mainThreadId = Environment.CurrentManagedThreadId;
        }

        public static bool IsMainThread =>
            mainThreadId != -1 && Environment.CurrentManagedThreadId == mainThreadId;

        public static Task<T> RunAsync<T>(Func<T> func, int timeoutMs = 8000)
        {
            if (IsMainThread)
            {
                try { return Task.FromResult(func()); }
                catch (Exception e) { return Task.FromException<T>(e); }
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner = RuntimeHost.ActiveColony;
            Queue.Enqueue(() =>
            {
                try
                {
                    if (tcs.Task.IsCompleted) return;
                    if (owner != null && !ReferenceEquals(owner, RuntimeHost.ActiveColony))
                        throw new OperationCanceledException("Colony session changed");
                    tcs.TrySetResult(func());
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
            });

            if (timeoutMs > 0)
            {
                var delay = Task.Delay(timeoutMs);
                return Task.WhenAny(tcs.Task, delay).ContinueWith(t =>
                {
                    if (t.Result == tcs.Task) return tcs.Task.GetAwaiter().GetResult();
                    tcs.TrySetCanceled(); // never run queued actions after a load timeout
                    throw new TimeoutException("Main thread execution timed out after " + timeoutMs + "ms (is RimWorld unfocused without Run in Background?)");
                });
            }
            return tcs.Task;
        }

        public static void Drain(int maxPerFrame = 32)
        {
            int count = 0;
            while (count < maxPerFrame && !LongEventHandler.AnyEventNowOrWaiting && Queue.TryDequeue(out Action act))
            {
                count++;
                try
                {
                    act();
                }
                catch (Exception e)
                {
                    Log.Warning("[RimAgent] MainThreadDispatcher action failed: " + e);
                }
            }
        }
    }
}
