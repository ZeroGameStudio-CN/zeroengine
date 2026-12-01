# ZeroEngine Leaderboards

`ZeroEngine.Leaderboards` provides asynchronous Top N, current-player rank, and score submission contracts. Install the package with your project's verified ZeroEngine UPM route. The core assembly needs only .NET. Inject an `ILeaderboardReader` and an `ILeaderboardWriter<TSubmission>` for the current distribution. The game resolves `BoardRef.Key`, scoring units and eligibility.

```csharp
ILeaderboardReader reader = provider;
var board = new BoardRef("weekly-time", LeaderboardOrder.LowerIsBetter);
var top = await reader.ReadTopAsync(board, 100, cancellationToken);
var self = await reader.ReadSelfAsync(board, cancellationToken);
```

Check `Status` first. A successful empty page is a valid empty board. A successful null self entry means the authenticated player is unranked. `Rank` and ordering come from the backend. A known update reports `Confirmed` even when a better prior score was retained, with `ScoreChanged` set to false. Use `Queued` for a durably accepted submission and `OutcomeUnknown` when a dispatched write could have reached the platform. Reconcile an unknown result before considering another write.

## Steamworks.NET

Reference `ZeroEngine.Leaderboards.Steam` from your desktop integration assembly. The assembly supports Steamworks.NET 2024.8.x through UPM. For the same SDK inside Assets, set the existing `STEAMWORKS_NET` symbol and use the SDK assembly name `com.rlabrecque.steamworks.net`. Core-only projects can omit Steamworks.NET.

Create one provider per host Steam session, pass the session's cancellation token, and start operations on the Unity main thread. The host owns Steam initialization, callbacks and shutdown.

```csharp
var steam = new SteamLeaderboardProvider(() => hostSteamIsReady, sessionEnded);
ILeaderboardReader reader = steam;
```

Existing boards are looked up by default. Provide a `canCreateBoard` predicate for intentional SDK-managed boards. Enable client uploads with a game-owned `canSubmitScore` predicate. It is checked before lookup and again immediately before dispatch. Ordinary Steam submission uses KeepBest. Games with trusted boards use their own authenticated writer and can use the Steam provider as a reader. The game's maintenance code can share the native upload lane through `UploadMaintenanceScoreAsync`.

Read cancellation and pre-dispatch submission cancellation complete as cancelled tasks. Cancellation, timeout, or I/O failure after native upload dispatch can return `OutcomeUnknown`. The provider retains the original native handle and waits for it to settle before starting the next call on the same lane. The lane never repeats the upload. Current-player queries and uploads each have a process-wide lane. The latter honors Steam's 10 uploads per 10 minutes limit. [Steamworks ISteamUserStats](https://partner.steamgames.com/doc/api/ISteamUserStats)
