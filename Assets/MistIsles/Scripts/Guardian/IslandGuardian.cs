using System;
using MistIsles.Rules;
using UnityEngine;

namespace MistIsles.Guardian
{
    /// <summary>
    /// What an island needs from its guardian: it sleeps until the rule card is answered,
    /// wakes up, is beaten by using the island's rule, and goes back to sleep if the player dies.
    /// Still Shore's crab, Whispering Pines' echo warden and the Drowned Isle's kraken all fit.
    /// </summary>
    public abstract class IslandGuardian : MonoBehaviour
    {
        public abstract string DisplayName { get; }

        /// <summary>Raised once when the guardian is beaten.</summary>
        public event Action Defeated;

        public abstract void SetRule(IslandRule newRule);

        /// <summary>Called by the IslandController when the rule card is answered correctly.</summary>
        public abstract void Awaken();

        /// <summary>Island reset after the player dies. Does nothing once the guardian is beaten.</summary>
        public abstract void ResetToDormant();

        protected void RaiseDefeated() => Defeated?.Invoke();
    }
}
