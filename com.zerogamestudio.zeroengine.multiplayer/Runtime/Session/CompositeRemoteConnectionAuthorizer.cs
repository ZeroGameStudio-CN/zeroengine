using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Session
{
    /// <summary>
    /// Composes multiple <see cref="IRemoteConnectionAuthorizer"/> gates fail-closed in order
    /// (e.g. <see cref="HostKickedPeerGuard"/> -&gt; platform lobby authorizer -&gt; custom policy).
    /// Transport-neutral so ListenHost, DedicatedServer, and custom transports share identical admission logic.
    /// </summary>
    public sealed class CompositeRemoteConnectionAuthorizer : IRemoteConnectionAuthorizer
    {
        private readonly IRemoteConnectionAuthorizer[] _authorizers;

        public CompositeRemoteConnectionAuthorizer(params IRemoteConnectionAuthorizer[] authorizers)
            : this((IEnumerable<IRemoteConnectionAuthorizer>)authorizers)
        {
        }

        public CompositeRemoteConnectionAuthorizer(IEnumerable<IRemoteConnectionAuthorizer> authorizers)
        {
            if (authorizers == null)
            {
                _authorizers = Array.Empty<IRemoteConnectionAuthorizer>();
                return;
            }

            var list = new List<IRemoteConnectionAuthorizer>();
            foreach (IRemoteConnectionAuthorizer authorizer in authorizers)
            {
                if (authorizer != null)
                {
                    list.Add(authorizer);
                }
            }

            _authorizers = list.ToArray();
        }

        public int Count => _authorizers.Length;

        public OperationResult AuthorizeRemoteUser(PlatformUserId userId)
        {
            for (int i = 0; i < _authorizers.Length; i++)
            {
                OperationResult result;
                try
                {
                    result = _authorizers[i].AuthorizeRemoteUser(userId);
                }
                catch (Exception exception)
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.UnauthorizedPeer,
                        "multiplayer.session.authorization_exception",
                        exception.GetType().Name);
                }

                if (!result.Succeeded)
                {
                    return result;
                }
            }

            return OperationResult.Success();
        }
    }
}
