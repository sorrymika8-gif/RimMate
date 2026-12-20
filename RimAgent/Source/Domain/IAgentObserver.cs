namespace RimAgent.Domain
{
    // Extensible per-agent observer interface attached to AgentClient.
    internal interface IAgentObserver
    {
        string Name { get; }
        void Observe(AgentClient client, ColonySession colony, PawnHandle handle, long nowMs);
    }
}
