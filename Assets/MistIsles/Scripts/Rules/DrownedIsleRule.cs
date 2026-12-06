namespace MistIsles.Rules
{
    /// <summary>
    /// Drowned Isle: the water protects the player.
    /// While the player stands in water (one of the island's puddles, the shallow water along the
    /// coast or the sea by the shore) no creature can hurt them: they stop at the water's edge,
    /// hiss and pace, and give up after a while. Their attacks miss. The kraken obeys the same law:
    /// its grab fails and its ink dissolves in water, and a tentacle that slams into water gets
    /// stuck, which is how it is beaten.
    /// On dry land the island's creatures are keen-eyed: they see further than anywhere else.
    /// </summary>
    [UnityEngine.CreateAssetMenu(fileName = "DrownedIsle_Rule", menuName = "Mist Isles/Rules/Drowned Isle (water protects you)")]
    public class DrownedIsleRule : IslandRule
    {
        [UnityEngine.SerializeField] private float sightMultiplier = 1.35f;

        public override bool PlayerProtected(in RuleContext ctx) => ctx.PlayerInWater;

        public override float PerceptionMultiplier(in RuleContext ctx) => sightMultiplier;
    }
}
