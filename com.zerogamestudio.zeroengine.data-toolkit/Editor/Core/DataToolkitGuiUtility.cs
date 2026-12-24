using System;
using System.Runtime.ExceptionServices;
using UnityEngine;

namespace ZGS.DataToolkit.Editor
{
    /// <summary>
    /// Shared IMGUI control-flow guard ensuring direct and reflection-wrapped
    /// <see cref="ExitGUIException"/> instances always unwind without triggering
    /// provider fault isolation or error banners.
    /// </summary>
    internal static class DataToolkitGuiUtility
    {
        public static void RethrowIfExitGui(Exception exception)
        {
            for (Exception cursor = exception; cursor != null; cursor = cursor.InnerException)
            {
                if (cursor is ExitGUIException)
                {
                    ExceptionDispatchInfo.Capture(cursor).Throw();
                }
            }
        }
    }
}
