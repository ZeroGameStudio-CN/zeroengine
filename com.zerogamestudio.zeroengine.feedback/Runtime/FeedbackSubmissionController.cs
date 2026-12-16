using System;
using System.Collections;
using System.Collections.Generic;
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

        internal static bool HasActiveSubmission => _activeSubmissionCount > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            _instance = null;
            _activeSubmissionCount = 0;
        }

        internal static void Run(
            FeedbackSubmissionController controller,
            FeedbackFormData data,
            Action<FeedbackSubmissionResult> completed)
        {
            if (controller == null)
            {
                completed?.Invoke(new FeedbackSubmissionResult(
                    string.Empty, false, FeedbackSubmissionFailure.InvalidRequest));
                return;
            }

            EnsureInstance().StartCoroutine(RunRoutine(controller, data, completed));
        }

        private static FeedbackSubmissionRunner EnsureInstance()
        {
            if (_instance != null)
                return _instance;

            var go = new GameObject("ZeroEngine Feedback Submission Runner")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            if (Application.isPlaying)
                DontDestroyOnLoad(go);
            _instance = go.AddComponent<FeedbackSubmissionRunner>();
            return _instance;
        }

        private static IEnumerator RunRoutine(
            FeedbackSubmissionController controller,
            FeedbackFormData data,
            Action<FeedbackSubmissionResult> completed)
        {
            _activeSubmissionCount++;
            try
            {
                yield return controller.Submit(data, completed);
            }
            finally
            {
                _activeSubmissionCount = Math.Max(0, _activeSubmissionCount - 1);
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;
        }
    }

    public sealed class FeedbackSubmissionController
    {
        private readonly FeedbackUiConfiguration _configuration;

        public bool IsSubmitting { get; private set; }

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
