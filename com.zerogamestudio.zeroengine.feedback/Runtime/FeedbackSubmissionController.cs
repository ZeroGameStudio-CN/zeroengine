using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using ZGS.Analytics;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Persistent coroutine host decoupling in-flight feedback packaging/enqueue from any
    /// view GameObject lifecycle so host-triggered closes cannot strand submissions or leak captures.
    /// </summary>
    internal sealed class FeedbackSubmissionRunner : MonoBehaviour
    {
        private static FeedbackSubmissionRunner _instance;
        private static int _activeSubmissionCount;
        private readonly List<Action> _activeAbortCallbacks = new();

        internal static bool HasActiveSubmission => _activeSubmissionCount > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            var existing = _instance;
            _instance = null;
            if (existing != null)
            {
                if (Application.isPlaying)
                    Destroy(existing.gameObject);
                else
                    DestroyImmediate(existing.gameObject);
            }
            _activeSubmissionCount = 0;
        }

        internal static void Run(
            FeedbackSubmissionController controller,
            FeedbackFormData data,
            Action<FeedbackSubmissionResult> completed,
            IReadOnlyList<FeedbackScreenshotService.FeedbackPendingEncode> pendingEncodes = null)
        {
            if (controller == null)
            {
                completed?.Invoke(new FeedbackSubmissionResult(
                    string.Empty, false, FeedbackSubmissionFailure.InvalidRequest));
                return;
            }

            FeedbackSubmissionRunner runner = EnsureInstance();
            runner.StartCoroutine(runner.RunRoutine(controller, data, pendingEncodes, completed));
        }

        private static FeedbackSubmissionRunner EnsureInstance()
        {
            if (_instance != null)
                return _instance;

            var go = new GameObject("ZeroEngine Feedback Submission Runner")
            {
                hideFlags = Application.isPlaying
                    ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                    : HideFlags.HideAndDontSave
            };
            if (Application.isPlaying)
                DontDestroyOnLoad(go);
            _instance = go.AddComponent<FeedbackSubmissionRunner>();
            return _instance;
        }

        private IEnumerator RunRoutine(
            FeedbackSubmissionController controller,
            FeedbackFormData data,
            IReadOnlyList<FeedbackScreenshotService.FeedbackPendingEncode> pendingEncodes,
            Action<FeedbackSubmissionResult> completed)
        {
            _activeSubmissionCount++;
            bool counted = true;
            bool completedNotified = false;
            Action abortCallback = null;

            void ReleaseCount()
            {
                if (!counted)
                    return;
                counted = false;
                _activeSubmissionCount = Math.Max(0, _activeSubmissionCount - 1);
                if (abortCallback != null)
                    _activeAbortCallbacks.Remove(abortCallback);
            }

            void NotifyOnce(FeedbackSubmissionResult value)
            {
                if (completedNotified)
                    return;
                completedNotified = true;
                ReleaseCount();
                completed?.Invoke(value);
            }

            abortCallback = () =>
            {
                try
                {
                    controller.AbortInFlightSubmission();
                    NotifyOnce(new FeedbackSubmissionResult(
                        string.Empty,
                        false,
                        FeedbackSubmissionFailure.PackageCreationFailed));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[FeedbackSubmission] aborted runner completion callback threw {ex.GetType().Name}");
                }
            };
            _activeAbortCallbacks.Add(abortCallback);

            try
            {
                if (pendingEncodes != null && pendingEncodes.Count > 0)
                {
                    float deadline = Time.realtimeSinceStartup + 10f;
                    bool anyPending = true;
                    while (anyPending && Time.realtimeSinceStartup < deadline)
                    {
                        anyPending = false;
                        for (int i = 0; i < pendingEncodes.Count; i++)
                        {
                            FeedbackScreenshotService.FeedbackPendingEncode encode = pendingEncodes[i];
                            if (encode == null || encode.IsCancelled)
                                continue;
                            if (encode.NeedsMainThreadFallback)
                                encode.CompleteMainThreadFallbackIfNeeded();
                            if (!encode.IsCompleted)
                                anyPending = true;
                        }

                        if (anyPending)
                            yield return null;
                    }

                    bool encodeUnavailable = false;
                    string unavailableReason = null;
                    for (int i = 0; i < pendingEncodes.Count; i++)
                    {
                        FeedbackScreenshotService.FeedbackPendingEncode encode = pendingEncodes[i];
                        if (encode == null)
                            continue;
                        if (encode.NeedsMainThreadFallback)
                            encode.CompleteMainThreadFallbackIfNeeded();
                        if (encode.IsCancelled)
                        {
                            encodeUnavailable = true;
                            unavailableReason = "Cancelled";
                            break;
                        }
                        if (!encode.IsCompleted)
                        {
                            encodeUnavailable = true;
                            unavailableReason = "Timeout";
                            break;
                        }
                        if (!encode.Succeeded || !File.Exists(encode.TargetPath))
                        {
                            encodeUnavailable = true;
                            unavailableReason = "EncodeFailed";
                            break;
                        }
                    }

                    if (encodeUnavailable)
                    {
                        Debug.LogWarning($"[FeedbackSubmission] failed code=F101 stage=screenshot_encode reason={unavailableReason}");
                        var encodeFailResult = new FeedbackSubmissionResult(
                            string.Empty,
                            false,
                            FeedbackSubmissionFailure.PackageCreationFailed);
                        try
                        {
                            FeedbackStatusCoordinator.HandleLocalResult(encodeFailResult, controller.Configuration);
                        }
                        catch (Exception ex)
                        {
                            Debug.LogWarning($"[FeedbackSubmission] status_hook=HandleLocalResult ignored exception={ex.GetType().Name}");
                        }
                        NotifyOnce(encodeFailResult);
                        yield break;
                    }
                }

                yield return controller.Submit(data, NotifyOnce);
            }
            finally
            {
                if (!completedNotified)
                    abortCallback();
                else
                    ReleaseCount();
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;

            if (_activeAbortCallbacks.Count > 0)
            {
                Action[] pendingAborts = _activeAbortCallbacks.ToArray();
                _activeAbortCallbacks.Clear();
                for (int i = 0; i < pendingAborts.Length; i++)
                    pendingAborts[i]?.Invoke();
            }
        }
    }

    public sealed class FeedbackSubmissionController
    {
        private readonly FeedbackUiConfiguration _configuration;

        internal FeedbackUiConfiguration Configuration => _configuration;

        public bool IsSubmitting { get; private set; }

        internal void AbortInFlightSubmission()
        {
            IsSubmitting = false;
        }

        public FeedbackSubmissionController(FeedbackUiConfiguration configuration = null)
        {
            _configuration = configuration ?? FeedbackPanel.CurrentConfiguration;
        }

        public IEnumerator Submit(
            FeedbackFormData data,
            Action<FeedbackSubmissionResult> completed)
        {
            if (IsSubmitting)
            {
                var duplicateResult = new FeedbackSubmissionResult(
                    string.Empty,
                    false,
                    FeedbackSubmissionFailure.InvalidRequest);
                try
                {
                    FeedbackStatusCoordinator.HandleLocalResult(duplicateResult, _configuration);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[FeedbackSubmission] status_hook=HandleLocalResult ignored exception={exception.GetType().Name}");
                }
                completed?.Invoke(duplicateResult);
                yield break;
            }

            IsSubmitting = true;
            var enumeratorStack = new Stack<IEnumerator>();
            FeedbackSubmissionResult result = default;
            bool hasResult = false;
            bool completedNotified = false;

            try
            {
                try
                {
                    FeedbackStatusCoordinator.HandleSubmitting(_configuration);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[FeedbackSubmission] status_hook=HandleSubmitting ignored exception={exception.GetType().Name}");
                }

                FeedbackSubmissionRequest request = null;
                try
                {
                    request = new FeedbackSubmissionRequest
                    {
                        UserMessage = data?.Description,
                        Contact = data?.Contact,
                        FilesToInclude = data?.Attachments ?? Array.Empty<string>()
                    };
                    if (!string.IsNullOrWhiteSpace(data?.Category))
                        request.ExtraData["feedback_category"] = data.Category.Trim();
                    _configuration.RequestDecorator?.Decorate(request);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[FeedbackSubmission] failed code={FeedbackFailureCodes.PackageCreation} stage=decorate reason={exception.GetType().Name}");
                    result = new FeedbackSubmissionResult(
                        string.Empty,
                        false,
                        FeedbackSubmissionFailure.PackageCreationFailed);
                    hasResult = true;
                }

                if (!hasResult)
                {
                    try
                    {
                        IEnumerator rootSubmission = FeedbackSubmissionService.Submit(
                            request,
                            submissionResult =>
                            {
                                result = submissionResult;
                                hasResult = true;
                            });
                        if (rootSubmission != null)
                            enumeratorStack.Push(rootSubmission);
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning($"[FeedbackSubmission] failed code={FeedbackFailureCodes.PackageCreation} stage=create_submit reason={exception.GetType().Name}");
                        result = new FeedbackSubmissionResult(
                            string.Empty,
                            false,
                            FeedbackSubmissionFailure.PackageCreationFailed);
                        hasResult = true;
                    }

                    // Step nested IEnumerators explicitly so exceptions thrown inside child coroutines
                    // are caught and never leave IsSubmitting stuck true.
                    while (!hasResult && enumeratorStack.Count > 0)
                    {
                        IEnumerator top = enumeratorStack.Peek();
                        bool moved;
                        object current = null;
                        try
                        {
                            moved = top.MoveNext();
                            if (moved)
                                current = top.Current;
                        }
                        catch (Exception exception)
                        {
                            Debug.LogWarning($"[FeedbackSubmission] failed code={FeedbackFailureCodes.PackageCreation} stage=submit reason={exception.GetType().Name}");
                            result = new FeedbackSubmissionResult(
                                string.Empty,
                                false,
                                FeedbackSubmissionFailure.PackageCreationFailed);
                            hasResult = true;
                            break;
                        }

                        if (!moved)
                        {
                            enumeratorStack.Pop();
                            DisposeQuietly(top);
                            continue;
                        }

                        if (current is IEnumerator nested)
                        {
                            enumeratorStack.Push(nested);
                            continue;
                        }

                        yield return current;
                    }
                }

                if (!hasResult)
                {
                    result = new FeedbackSubmissionResult(
                        string.Empty,
                        false,
                        FeedbackSubmissionFailure.PackageCreationFailed);
                }

                IsSubmitting = false;
                try
                {
                    FeedbackStatusCoordinator.HandleLocalResult(result, _configuration);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[FeedbackSubmission] status_hook=HandleLocalResult ignored exception={exception.GetType().Name}");
                }

                completedNotified = true;
                completed?.Invoke(result);
            }
            finally
            {
                while (enumeratorStack.Count > 0)
                    DisposeQuietly(enumeratorStack.Pop());

                // Guarantees IsSubmitting resets even if the host coroutine is aborted mid-flight.
                IsSubmitting = false;
                if (!completedNotified)
                {
                    var abortedResult = hasResult
                        ? result
                        : new FeedbackSubmissionResult(string.Empty, false, FeedbackSubmissionFailure.PackageCreationFailed);
                    try
                    {
                        completed?.Invoke(abortedResult);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[FeedbackSubmission] aborted completion callback threw {ex.GetType().Name}");
                    }
                }
            }
        }

        private static void DisposeQuietly(IEnumerator enumerator)
        {
            if (enumerator is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch
                {
                    // Best-effort cleanup of aborted enumerators.
                }
            }
        }
    }
}
