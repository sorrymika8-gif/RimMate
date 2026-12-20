using System;

namespace RimAgent.Core
{
    // Driven by real time on the main thread, including while paused. Successful
    // steps are never replayed when a later step needs to retry.
    internal sealed class StartupStep
    {
        private readonly string name;
        private long nextAttempt;
        private int failures;
        public bool Complete { get; private set; }

        public StartupStep(string name) => this.name = name;

        public bool TryRun(long now, Action action)
        {
            if (Complete || now < nextAttempt) return Complete;
            try
            {
                action();
                Complete = true;
            }
            catch (Exception e)
            {
                long delay = 1000L << Math.Min(failures++, 5);
                nextAttempt = now + delay;
                AgentLog.Warn(name + " failed (retry in " + delay + " ms): " + e);
            }
            return Complete;
        }
    }
}
