
namespace ZeroEngine.UI
{
    public enum ConnectionState { Locked, Reachable, Learned }
    public enum ConnectionInteraction { Idle, Focus, Confirmed }
    public enum ConnectionEnd { None, Source, Destination }
    public enum ConnectionFlow { None, SourcePreview, Forward, Reverse }

    /// <summary>
    /// Selects at most one moving cue for a link. Hosts supply its real topology and resolved state.
    /// Drawing, focus visuals, confirmation input and animation timing belong to the host.
    /// </summary>
    public readonly struct ConnectionFlowPreset
    {
        /// <summary>Eligible sources breathe at idle. Learned one-way links travel at idle and during focus.</summary>
        public static ConnectionFlowPreset Progression { get; } = new(showIdle: true, showFocus: true);
        /// <summary>Shows direction when the user focuses a node or confirms a change.</summary>
        public static ConnectionFlowPreset OnFocus { get; } = new(showIdle: false, showFocus: true);
        /// <summary>Only a confirmed, newly reachable link carries a moving cue.</summary>
        public static ConnectionFlowPreset OnConfirmation { get; } = new(showIdle: false, showFocus: false);

        private readonly bool showIdle;
        private readonly bool showFocus;

        public ConnectionFlowPreset(bool showIdle, bool showFocus)
        {
            this.showIdle = showIdle;
            this.showFocus = showFocus;
        }

        /// <param name="state">The current state, as resolved by the host.</param>
        /// <param name="reciprocal">Whether the endpoints reference each other.</param>
        /// <param name="interaction">The owning interaction. A caller sends Confirmed in preference to Focus or Idle.</param>
        /// <param name="focusedEnd">The focused endpoint, or None when focus is elsewhere in the same graph.</param>
        /// <param name="becameReachable">Whether this confirmation just made this specific link reachable.</param>
        public ConnectionFlow Resolve(ConnectionState state, bool reciprocal, ConnectionInteraction interaction,
            ConnectionEnd focusedEnd = ConnectionEnd.None, bool becameReachable = false)
        {
            if (state != ConnectionState.Reachable && state != ConnectionState.Learned)
                return ConnectionFlow.None;

            switch (interaction)
            {
                case ConnectionInteraction.Confirmed:
                    return state == ConnectionState.Reachable && becameReachable ? ConnectionFlow.Forward : ConnectionFlow.None;
                case ConnectionInteraction.Focus:
                    if (!showFocus || (focusedEnd != ConnectionEnd.Source && focusedEnd != ConnectionEnd.Destination))
                        return ConnectionFlow.None;
                    if (state == ConnectionState.Reachable) return ConnectionFlow.SourcePreview;
                    return reciprocal && focusedEnd == ConnectionEnd.Destination ? ConnectionFlow.Reverse : ConnectionFlow.Forward;
                case ConnectionInteraction.Idle:
                    if (!showIdle) return ConnectionFlow.None;
                    if (state == ConnectionState.Reachable) return ConnectionFlow.SourcePreview;
                    return reciprocal ? ConnectionFlow.None : ConnectionFlow.Forward;
                default:
                    return ConnectionFlow.None;
            }
        }
    }
}
