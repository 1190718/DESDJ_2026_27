using MistIsles.Bosses.Kraken;
using UnityEngine;

namespace MistIsles.World
{
    /// <summary>
    /// Where the player counts as "in the water" for the Drowned Isle rule: inside a puddle or a
    /// shallow-water zone (both are KrakenWaterZone triggers, so the kraken agrees), or standing on
    /// the sea surface itself (the Water layer, which the player can wade on near the shore).
    /// </summary>
    public static class ShallowWater
    {
        private const int WaterLayer = 4;

        public static bool ContainsFeet(Vector3 feet)
        {
            if (KrakenWaterZone.AnyContainsFeet(feet))
                return true;
            if (Physics.Raycast(feet + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 1.1f, ~0, QueryTriggerInteraction.Ignore))
                return hit.collider.gameObject.layer == WaterLayer || hit.collider.gameObject.name == "Ocean";
            return false;
        }
    }
}
