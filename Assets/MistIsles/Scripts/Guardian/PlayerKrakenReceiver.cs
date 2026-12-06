using MistIsles.Bosses.Kraken;
using MistIsles.Core;
using UnityEngine;

namespace MistIsles.Guardian
{
    /// <summary>Kraken hits arrive through the player's normal Health (damage numbers, death, respawn).</summary>
    public class PlayerKrakenReceiver : MonoBehaviour, IKrakenDamageable
    {
        public void TakeKrakenDamage(KrakenHitInfo hit)
        {
            Health h = GetComponent<Health>();
            if (h != null)
                h.TakeDamage(new DamageInfo(hit.damage, hit.point, hit.direction, null));
        }
    }
}
