using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.Multiplayer.Presentation
{
    /// <summary>
    /// Canonical localization keys emitted by ZeroEngine.Multiplayer presentation ViewModels.
    /// Consumers map these keys through ZE.Localization or a custom table resolver.
    /// </summary>
    public static class MultiplayerLocalizationKeys
    {
        public const string LobbyTitleBrowse = "multiplayer.lobby.title.browse";
        public const string LobbyTitleRoom = "multiplayer.lobby.title.room";
        public const string LobbyActionCreate = "multiplayer.lobby.action.create";
        public const string LobbyActionContinue = "multiplayer.lobby.action.continue";
        public const string LobbyActionJoin = "multiplayer.lobby.action.join";
        public const string LobbyActionRefresh = "multiplayer.lobby.action.refresh";
        public const string LobbyActionInvite = "multiplayer.lobby.action.invite";
        public const string LobbyActionReady = "multiplayer.lobby.action.ready";
        public const string LobbyActionUnready = "multiplayer.lobby.action.unready";
        public const string LobbyActionStart = "multiplayer.lobby.action.start";
        public const string LobbyActionRematch = "multiplayer.lobby.action.rematch";
        public const string LobbyActionLeave = "multiplayer.lobby.action.leave";
        public const string LobbyActionLeaveConfirm = "multiplayer.lobby.action.leave_confirm";
        public const string LobbyActionBack = "multiplayer.lobby.action.back";
        public const string LobbyActionAcceptInvite = "multiplayer.lobby.action.accept_invite";
        public const string LobbyActionDeclineInvite = "multiplayer.lobby.action.decline_invite";
        public const string LobbyStatusOffline = "multiplayer.lobby.status.offline";
        public const string LobbyStatusReady = "multiplayer.lobby.status.ready";
        public const string LobbyStatusWaitingMembers = "multiplayer.lobby.status.waiting_members";
        public const string LobbyStatusHostLeaveConfirm = "multiplayer.lobby.status.host_leave_confirm";
        public const string LobbyStatusEmptyRooms = "multiplayer.lobby.status.empty_rooms";
        public const string LobbyStatusInvitePending = "multiplayer.lobby.status.invite_pending";
        public const string LobbyPasswordOptionalPlaceholder = "multiplayer.lobby.password.optional";
        public const string LobbyPasswordRequiredPlaceholder = "multiplayer.lobby.password.required";

        public const string RunTitleDefault = "multiplayer.run.title.default";
        public const string RunChoiceWaiting = "multiplayer.run.choice.waiting";
        public const string RunChoicePrompt = "multiplayer.run.choice.prompt";
        public const string RunRescueDowned = "multiplayer.run.rescue.downed";
        public const string RunRescueAssisting = "multiplayer.run.rescue.assisting";
        public const string RunRescueBeingAssisted = "multiplayer.run.rescue.being_assisted";

        public const string SeatBadgeFormat = "multiplayer.seat.badge";
    }

    public interface IMultiplayerTextResolver
    {
        string Resolve(string key, IReadOnlyList<string> arguments = null);
    }

    /// <summary>
    /// Simple fallback resolver backed by an optional delegate. Never throws on bad format strings.
    /// </summary>
    public sealed class DelegateMultiplayerTextResolver : IMultiplayerTextResolver
    {
        public static readonly DelegateMultiplayerTextResolver Identity = new DelegateMultiplayerTextResolver(null);

        private readonly Func<string, string> _lookup;

        public DelegateMultiplayerTextResolver(Func<string, string> lookup)
        {
            _lookup = lookup;
        }

        public string Resolve(string key, IReadOnlyList<string> arguments = null)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            string template = _lookup != null ? (_lookup(key) ?? key) : key;
            if (arguments == null || arguments.Count == 0)
            {
                return template;
            }

            object[] boxed = new object[arguments.Count];
            for (int i = 0; i < arguments.Count; i++)
            {
                boxed[i] = arguments[i] ?? string.Empty;
            }

            try
            {
                return string.Format(CultureInfo.InvariantCulture, template, boxed);
            }
            catch (FormatException)
            {
                return template + " (" + string.Join(", ", arguments) + ")";
            }
        }
    }
}
