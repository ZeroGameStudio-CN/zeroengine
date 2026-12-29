using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public enum CommunicationChannelKind : byte
    {
        Room = 0,
        Team = 1,
        System = 2,
        Danmaku = 3,
        Whisper = 4
    }

    public enum CommunicationMessageKind : byte
    {
        FreeText = 0,
        PresetPhrase = 1,
        Emote = 2,
        SystemNotice = 3,
        CommandFeedback = 4
    }

    public enum CommunicationDecision : byte
    {
        Allow = 0,
        DowngradeToPresetOnly = 1,
        DenySilent = 2,
        DenyWithNotice = 3
    }

    public readonly struct CommunicationEvaluation : IEquatable<CommunicationEvaluation>
    {
        private readonly string _reasonKey;

        public CommunicationEvaluation(
            CommunicationDecision decision,
            string reasonKey = "",
            bool shouldNotifySender = false)
        {
            Decision = decision;
            _reasonKey = reasonKey ?? string.Empty;
            ShouldNotifySender = shouldNotifySender;
        }

        public CommunicationDecision Decision { get; }
        public string ReasonKey => _reasonKey ?? string.Empty;
        public bool ShouldNotifySender { get; }
        public bool IsAllowed => Decision == CommunicationDecision.Allow;

        public static CommunicationEvaluation Allowed => new CommunicationEvaluation(CommunicationDecision.Allow);

        public static CommunicationEvaluation DenySilent(string reasonKey = "multiplayer.chat.restricted")
        {
            return new CommunicationEvaluation(CommunicationDecision.DenySilent, reasonKey, false);
        }

        public static CommunicationEvaluation DenyWithNotice(string reasonKey = "multiplayer.chat.restricted")
        {
            return new CommunicationEvaluation(CommunicationDecision.DenyWithNotice, reasonKey, true);
        }

        public static CommunicationEvaluation DowngradeToPreset(string reasonKey = "multiplayer.chat.preset_only")
        {
            return new CommunicationEvaluation(CommunicationDecision.DowngradeToPresetOnly, reasonKey, true);
        }

        public bool Equals(CommunicationEvaluation other)
        {
            return Decision == other.Decision &&
                   ShouldNotifySender == other.ShouldNotifySender &&
                   string.Equals(ReasonKey, other.ReasonKey, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is CommunicationEvaluation other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine((int)Decision, ShouldNotifySender, StringComparer.Ordinal.GetHashCode(ReasonKey));
        }

        public static bool operator ==(CommunicationEvaluation left, CommunicationEvaluation right) => left.Equals(right);
        public static bool operator !=(CommunicationEvaluation left, CommunicationEvaluation right) => !left.Equals(right);
    }

    /// <summary>
    /// Evaluates sender and per-recipient platform communication privileges (console TRC/Lotcheck,
    /// parental controls, cross-play restrictions, and user mute/block lists).
    /// </summary>
    public interface ICommunicationPrivilegePolicy
    {
        bool CanSendFreeText(UserIdentityKey sender, CommunicationChannelKind channel);

        CommunicationEvaluation EvaluateSend(
            UserIdentityKey sender,
            CommunicationChannelKind channel,
            CommunicationMessageKind messageKind);

        CommunicationEvaluation EvaluateDelivery(
            UserIdentityKey sender,
            UserIdentityKey recipient,
            CommunicationChannelKind channel,
            CommunicationMessageKind messageKind);
    }

    public enum TextModerationOutcome : byte
    {
        Allowed = 0,
        Filtered = 1,
        Blocked = 2,
        Unavailable = 3
    }

    public readonly struct TextModerationResult
    {
        private readonly string _filteredText;
        private readonly string _reasonKey;

        public TextModerationResult(
            TextModerationOutcome outcome,
            string filteredText = "",
            string reasonKey = "")
        {
            Outcome = outcome;
            _filteredText = filteredText ?? string.Empty;
            _reasonKey = reasonKey ?? string.Empty;
        }

        public TextModerationOutcome Outcome { get; }
        public string FilteredText => _filteredText ?? string.Empty;
        public string ReasonKey => _reasonKey ?? string.Empty;
        public bool IsDeliverable => Outcome == TextModerationOutcome.Allowed || Outcome == TextModerationOutcome.Filtered;

        public static TextModerationResult Allow(string text)
        {
            return new TextModerationResult(TextModerationOutcome.Allowed, text);
        }

        public static TextModerationResult Filter(string filteredText, string reasonKey = "multiplayer.chat.filtered")
        {
            return new TextModerationResult(TextModerationOutcome.Filtered, filteredText, reasonKey);
        }

        public static TextModerationResult Block(string reasonKey = "multiplayer.chat.blocked")
        {
            return new TextModerationResult(TextModerationOutcome.Blocked, string.Empty, reasonKey);
        }

        public static TextModerationResult Unavailable(string reasonKey = "multiplayer.chat.filter_unavailable")
        {
            return new TextModerationResult(TextModerationOutcome.Unavailable, string.Empty, reasonKey);
        }
    }

    public interface ITextModerationFilter
    {
        bool IsAvailable { get; }

        Task<TextModerationResult> FilterAsync(
            string text,
            UserIdentityKey sender,
            CommunicationChannelKind channel,
            CancellationToken cancellationToken);
    }

    public readonly struct CommunicationReport
    {
        public CommunicationReport(
            SessionId sessionId,
            UserIdentityKey reporter,
            UserIdentityKey reportedUser,
            ulong messageId,
            string reasonCode,
            string note = "")
        {
            SessionId = sessionId;
            Reporter = reporter;
            ReportedUser = reportedUser;
            MessageId = messageId;
            ReasonCode = reasonCode == null ? string.Empty : reasonCode.Trim();
            Note = note ?? string.Empty;
        }

        public SessionId SessionId { get; }
        public UserIdentityKey Reporter { get; }
        public UserIdentityKey ReportedUser { get; }
        public ulong MessageId { get; }
        public string ReasonCode { get; }
        public string Note { get; }
    }

    public interface ICommunicationReportSink
    {
        Task<OperationResult> SubmitReportAsync(
            CommunicationReport report,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Configurable pure-C# communication privilege policy supporting fail-closed console/parental
    /// restrictions, cross-play free-text gating, and per-recipient mute/block lists.
    /// </summary>
    public sealed class ConfigurableCommunicationPrivilegePolicy : ICommunicationPrivilegePolicy
    {
        private readonly object _gate = new object();
        private readonly HashSet<UserIdentityKey> _freeTextPermittedUsers = new HashSet<UserIdentityKey>();
        private readonly HashSet<UserIdentityKey> _presetOnlyUsers = new HashSet<UserIdentityKey>();
        private readonly HashSet<UserIdentityKey> _crossPlayRestrictedUsers = new HashSet<UserIdentityKey>();
        private readonly Dictionary<UserIdentityKey, HashSet<UserIdentityKey>> _blockedByRecipient =
            new Dictionary<UserIdentityKey, HashSet<UserIdentityKey>>();

        public ConfigurableCommunicationPrivilegePolicy(bool defaultAllowFreeText)
        {
            DefaultAllowFreeText = defaultAllowFreeText;
        }

        public bool DefaultAllowFreeText { get; }

        public static ConfigurableCommunicationPrivilegePolicy CreateFailClosed()
        {
            return new ConfigurableCommunicationPrivilegePolicy(defaultAllowFreeText: false);
        }

        public static ConfigurableCommunicationPrivilegePolicy CreatePermissive()
        {
            return new ConfigurableCommunicationPrivilegePolicy(defaultAllowFreeText: true);
        }

        public void SetFreeTextPrivilege(UserIdentityKey user, bool allowed)
        {
            if (user.IsEmpty)
            {
                return;
            }

            lock (_gate)
            {
                if (allowed)
                {
                    _presetOnlyUsers.Remove(user);
                    _freeTextPermittedUsers.Add(user);
                }
                else
                {
                    _freeTextPermittedUsers.Remove(user);
                    _presetOnlyUsers.Add(user);
                }
            }
        }

        public void SetCrossPlayCommunicationRestricted(UserIdentityKey user, bool restricted)
        {
            if (user.IsEmpty)
            {
                return;
            }

            lock (_gate)
            {
                if (restricted)
                {
                    _crossPlayRestrictedUsers.Add(user);
                }
                else
                {
                    _crossPlayRestrictedUsers.Remove(user);
                }
            }
        }

        public void SetBlocked(UserIdentityKey recipient, UserIdentityKey sender, bool blocked)
        {
            if (recipient.IsEmpty || sender.IsEmpty)
            {
                return;
            }

            lock (_gate)
            {
                if (blocked)
                {
                    if (!_blockedByRecipient.TryGetValue(recipient, out HashSet<UserIdentityKey> set))
                    {
                        set = new HashSet<UserIdentityKey>();
                        _blockedByRecipient[recipient] = set;
                    }

                    set.Add(sender);
                }
                else if (_blockedByRecipient.TryGetValue(recipient, out HashSet<UserIdentityKey> set))
                {
                    set.Remove(sender);
                    if (set.Count == 0)
                    {
                        _blockedByRecipient.Remove(recipient);
                    }
                }
            }
        }

        public void ClearBlocksForRecipient(UserIdentityKey recipient)
        {
            if (recipient.IsEmpty)
            {
                return;
            }

            lock (_gate)
            {
                _blockedByRecipient.Remove(recipient);
            }
        }

        public bool CanSendFreeText(UserIdentityKey sender, CommunicationChannelKind channel)
        {
            if (channel == CommunicationChannelKind.System)
            {
                return false;
            }

            return HasFreeTextPermission(sender);
        }

        public CommunicationEvaluation EvaluateSend(
            UserIdentityKey sender,
            CommunicationChannelKind channel,
            CommunicationMessageKind messageKind)
        {
            if (messageKind == CommunicationMessageKind.SystemNotice ||
                messageKind == CommunicationMessageKind.CommandFeedback)
            {
                return CommunicationEvaluation.Allowed;
            }

            if (messageKind == CommunicationMessageKind.FreeText && !CanSendFreeText(sender, channel))
            {
                return CommunicationEvaluation.DowngradeToPreset("multiplayer.chat.free_text_restricted");
            }

            return CommunicationEvaluation.Allowed;
        }

        public CommunicationEvaluation EvaluateDelivery(
            UserIdentityKey sender,
            UserIdentityKey recipient,
            CommunicationChannelKind channel,
            CommunicationMessageKind messageKind)
        {
            if (messageKind == CommunicationMessageKind.SystemNotice ||
                messageKind == CommunicationMessageKind.CommandFeedback)
            {
                return CommunicationEvaluation.Allowed;
            }

            if (IsBlocked(recipient, sender))
            {
                return CommunicationEvaluation.DenySilent("multiplayer.chat.sender_blocked");
            }

            if (IsCrossPlayDenied(sender, recipient))
            {
                return CommunicationEvaluation.DenySilent("multiplayer.chat.crossplay_restricted");
            }

            if (messageKind == CommunicationMessageKind.FreeText && !HasFreeTextPermission(recipient))
            {
                return CommunicationEvaluation.DenySilent("multiplayer.chat.recipient_preset_only");
            }

            return CommunicationEvaluation.Allowed;
        }

        private bool HasFreeTextPermission(UserIdentityKey user)
        {
            lock (_gate)
            {
                if (_presetOnlyUsers.Contains(user))
                {
                    return false;
                }

                if (_freeTextPermittedUsers.Contains(user))
                {
                    return true;
                }

                return DefaultAllowFreeText;
            }
        }

        private bool IsBlocked(UserIdentityKey recipient, UserIdentityKey sender)
        {
            lock (_gate)
            {
                return _blockedByRecipient.TryGetValue(recipient, out HashSet<UserIdentityKey> set) &&
                       set.Contains(sender);
            }
        }

        private bool IsCrossPlayDenied(UserIdentityKey sender, UserIdentityKey recipient)
        {
            if (sender.IsEmpty || recipient.IsEmpty || sender == recipient)
            {
                return false;
            }

            bool differentProviders = !string.Equals(sender.ProviderId, recipient.ProviderId, StringComparison.Ordinal);
            if (!differentProviders)
            {
                return false;
            }

            lock (_gate)
            {
                return _crossPlayRestrictedUsers.Contains(sender) || _crossPlayRestrictedUsers.Contains(recipient);
            }
        }
    }
}
