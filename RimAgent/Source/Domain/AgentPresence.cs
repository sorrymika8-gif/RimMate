using System;
using System.Threading;

namespace RimAgent.Domain
{
    // One instance per AgentClient (and therefore per loaded game). A tool call, not
    // a desktop process or a conversation id, is evidence that the agent is here.
    internal sealed class AgentPresence
    {
        private int streams;
        private long lastSeenTicks;
        public int Streams => Volatile.Read(ref streams);
        public DateTime LastSeenUtc => new DateTime(Interlocked.Read(ref lastSeenTicks), DateTimeKind.Utc);
        public bool IsOnline => OnlineAt(DateTime.UtcNow);
        internal bool OnlineAt(DateTime now) => Streams > 0 || (now - LastSeenUtc).TotalSeconds < 120;
        public void Touch() => Interlocked.Exchange(ref lastSeenTicks, DateTime.UtcNow.Ticks);
        public void AdjustStreams(int delta)
        {
            int before;
            do
            {
                before = Streams;
            } while (Interlocked.CompareExchange(ref streams, Math.Max(0, before + delta), before) != before);
            Touch();
        }
    }
}
