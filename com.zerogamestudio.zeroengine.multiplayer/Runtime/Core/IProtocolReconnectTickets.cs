namespace ZeroEngine.Multiplayer
{
    /// <summary>Adapts a game's reconnect-ticket format and identity context without a transport SDK.</summary>
    public interface IProtocolReconnectTickets<TIdentity>
    {
        bool HasTicket(TIdentity identity);
        bool Validate(TIdentity identity, string presentedTicket);
        string Issue(TIdentity identity);
    }
}
