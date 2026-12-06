using UnityEngine;

namespace MistIsles.Core
{
    /// <summary>
    /// Setting a parameter on an Animator that is not playing a controller (disabled, inactive,
    /// not initialised yet, or without a controller) logs a warning with a stack trace every call.
    /// From Update that flooded the Console and the Editor log (hundreds of thousands of lines per
    /// session) and cost frame time. Check this first.
    /// </summary>
    public static class AnimatorSafety
    {
        public static bool CanPlay(this Animator a) =>
            a != null && a.isActiveAndEnabled && a.runtimeAnimatorController != null && a.isInitialized;
    }
}
