using StarterAssets;
using UnityEngine;

namespace MistIsles.Player
{
    /// <summary>
    /// The crouch pose, made from the normal walk: there is no crouch clip for the hero, so while
    /// the ThirdPersonController crouches, the body is lowered and tilted forward in the animator's
    /// IK pass while the feet are held where the walk animation puts them. The knees bend to make up
    /// the difference, so standing still is a crouch and walking is a crouched sneak.
    ///
    /// Sits on the hero model (the GameObject with the humanoid Animator); PlayerGroundingAssist adds
    /// it at start. Needs "IK Pass" on the animator's Base Layer (the setup turns it on in
    /// MistIsles_Player.controller).
    /// </summary>
    [RequireComponent(typeof(Animator))]
    public class PlayerCrouchPose : MonoBehaviour
    {
        [Tooltip("How far the hips go down, as a share of their standing height.")]
        [SerializeField, Range(0f, 0.5f)] private float depth = 0.3f;
        [Tooltip("Forward lean of the upper body, in degrees.")]
        [SerializeField, Range(0f, 40f)] private float lean = 16f;
        [Tooltip("Seconds to go down or come back up.")]
        [SerializeField] private float blendTime = 0.18f;

        private Animator animator;
        private ThirdPersonController controller;
        private float weight;
        private float hipsHeight = -1f;

        private void Awake()
        {
            animator = GetComponent<Animator>();
            controller = GetComponentInParent<ThirdPersonController>();
        }

        private void Update()
        {
            bool crouching = controller != null && controller.enabled && controller.IsCrouching;
            weight = Mathf.MoveTowards(weight, crouching ? 1f : 0f, Time.deltaTime / Mathf.Max(0.01f, blendTime));
        }

        private void LateUpdate()
        {
            // measure the standing hip height once, while not crouching
            if (hipsHeight < 0f && weight <= 0f && animator != null && animator.isHuman)
            {
                Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                if (hips != null)
                    hipsHeight = Mathf.Max(0.2f, hips.position.y - transform.position.y);
            }
        }

        private void OnAnimatorIK(int layerIndex)
        {
            if (layerIndex != 0 || weight <= 0.001f || animator == null || !animator.isHuman)
                return;
            float w = Mathf.SmoothStep(0f, 1f, weight);
            float h = hipsHeight > 0f ? hipsHeight : 0.9f * transform.lossyScale.y;

            // feet stay where the walk puts them...
            Vector3 leftFoot = animator.GetIKPosition(AvatarIKGoal.LeftFoot);
            Quaternion leftRot = animator.GetIKRotation(AvatarIKGoal.LeftFoot);
            Vector3 rightFoot = animator.GetIKPosition(AvatarIKGoal.RightFoot);
            Quaternion rightRot = animator.GetIKRotation(AvatarIKGoal.RightFoot);

            // ...while the body goes down and leans forward
            animator.bodyPosition += Vector3.down * (h * depth * w);
            animator.bodyRotation = Quaternion.AngleAxis(lean * w, transform.right) * animator.bodyRotation;

            animator.SetIKPositionWeight(AvatarIKGoal.LeftFoot, w);
            animator.SetIKRotationWeight(AvatarIKGoal.LeftFoot, w);
            animator.SetIKPosition(AvatarIKGoal.LeftFoot, leftFoot);
            animator.SetIKRotation(AvatarIKGoal.LeftFoot, leftRot);
            animator.SetIKPositionWeight(AvatarIKGoal.RightFoot, w);
            animator.SetIKRotationWeight(AvatarIKGoal.RightFoot, w);
            animator.SetIKPosition(AvatarIKGoal.RightFoot, rightFoot);
            animator.SetIKRotation(AvatarIKGoal.RightFoot, rightRot);
        }
    }
}
