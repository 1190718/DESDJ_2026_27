using UnityEngine;

public class CheckpointManager : MonoBehaviour
{
    [SerializeField] private Checkpoint[] checkpoints;

    private int currentCheckpointIndex = 0;

    private void Start()
    {
        for (int i = 0; i < checkpoints.Length; i++)
        {
            // The final checkpoint starts hidden
            if (i == checkpoints.Length - 1)
            {
                checkpoints[i].gameObject.SetActive(false);
            }
            else
            {
                // Only the first checkpoint starts active
                checkpoints[i].Initialize(this, i == 0);
            }
        }
    }

    public void CheckpointCompleted(Checkpoint completedCheckpoint)
    {
        // A card at or after the current one (an island cleared with the F8 test key never
        // completed its card, so the order can skip ahead). Earlier cards are already done.
        int index = System.Array.IndexOf(checkpoints, completedCheckpoint);
        if (index < currentCheckpointIndex)
            return;
        currentCheckpointIndex = index;

        // If this checkpoint belongs to an island with a hidden rule, the island must be
        // cleared (guardian defeated) before the next checkpoint unlocks.
        MistIsles.World.IslandController island =
            completedCheckpoint.GetComponentInParent<MistIsles.World.IslandController>();
        if (island != null)
            island.RuleSolved(AdvanceToNextCheckpoint);
        else
            AdvanceToNextCheckpoint();
    }

    /// <summary>
    /// Makes an island's card touchable once the island reveals it (all map fragments found),
    /// even if the card before it was never completed through this manager.
    /// </summary>
    public void Unlock(Checkpoint checkpoint)
    {
        if (checkpoint == null || checkpoint.IsCompleted)
            return;
        if (!checkpoint.gameObject.activeSelf)
            checkpoint.gameObject.SetActive(true);
        checkpoint.Initialize(this, true);
    }

    private void AdvanceToNextCheckpoint()
    {
        // Move to the next checkpoint
        currentCheckpointIndex++;

        // If there is another checkpoint
        if (currentCheckpointIndex < checkpoints.Length)
        {
            Checkpoint nextCheckpoint = checkpoints[currentCheckpointIndex];
            // The final checkpoint starts hidden, so show it when it becomes the target.
            nextCheckpoint.gameObject.SetActive(true);
            nextCheckpoint.Initialize(this, true);
        }
    }
}