using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/* Note: animations are called via the controller for both the character and capsule using animator null checks
 *
 * Mist Isles changes (the rest is the Starter Assets controller as imported):
 *  - Movement feel: constant acceleration / braking instead of the long exponential glide, the
 *    character moves the way its body faces (no sideways skating while it turns), sharp turns slow
 *    it down first, less steering in the air, and it follows slopes and steps down instead of
 *    bouncing off them. The walk/run animation plays at the speed the character really moves.
 *  - Crouch: hold Ctrl (or click the left stick on a gamepad) to sneak at CrouchSpeed. The capsule
 *    and the camera go down; it only stands up again where there is room. MistIsles' PlayerCrouchPose
 *    bends the knees of the model, and PlayerNoise makes crouched steps almost silent.
 */

namespace StarterAssets
{
    [RequireComponent(typeof(CharacterController))]
#if ENABLE_INPUT_SYSTEM
    [RequireComponent(typeof(PlayerInput))]
#endif
    public class ThirdPersonController : MonoBehaviour
    {
        [Header("Player")]
        [Tooltip("Move speed of the character in m/s")]
        public float MoveSpeed = 2.0f;

        [Tooltip("Sprint speed of the character in m/s")]
        public float SprintSpeed = 5.335f;

        [Tooltip("How fast the character turns to face movement direction")]
        [Range(0.0f, 0.3f)]
        public float RotationSmoothTime = 0.08f;

        [Tooltip("Acceleration and deceleration (animation blending only; movement uses Acceleration / Deceleration)")]
        public float SpeedChangeRate = 10.0f;

        [Header("Movement Feel")]
        [Tooltip("How fast the character speeds up, in m/s per second")]
        public float Acceleration = 14.0f;

        [Tooltip("How fast the character stops when the keys are released, in m/s per second")]
        public float Deceleration = 20.0f;

        [Tooltip("Turns sharper than this (degrees) slow the character down while the body turns")]
        [Range(30.0f, 180.0f)]
        public float SharpTurnAngle = 75.0f;

        [Tooltip("How much the character can change speed and direction in the air (0 = none, 1 = as on the ground)")]
        [Range(0.0f, 1.0f)]
        public float AirControl = 0.35f;

        [Tooltip("Follow slopes and small steps down instead of bouncing off them")]
        public bool SnapToGround = true;

        [Header("Crouch")]
        [Tooltip("Speed while crouching, in m/s")]
        public float CrouchSpeed = 1.4f;

        [Tooltip("Height of the capsule while crouching, relative to standing")]
        [Range(0.4f, 1.0f)]
        public float CrouchHeightFactor = 0.65f;

        [Tooltip("How far the camera goes down while crouching, in metres")]
        public float CrouchCameraDrop = 0.45f;

        [Tooltip("Ctrl toggles crouching instead of being held")]
        public bool CrouchToggle = false;

        public AudioClip LandingAudioClip;
        public AudioClip[] FootstepAudioClips;
        [Range(0, 1)] public float FootstepAudioVolume = 0.5f;
        [Tooltip("Set at runtime when another component plays the footsteps (Mist Isles: PlayerFootsteps).")]
        [HideInInspector] public bool ExternalFootsteps;

        [Space(10)]
        [Tooltip("The height the player can jump")]
        public float JumpHeight = 1.2f;

        [Tooltip("The character uses its own gravity value. The engine default is -9.81f")]
        public float Gravity = -15.0f;

        [Space(10)]
        [Tooltip("Time required to pass before being able to jump again. Set to 0f to instantly jump again")]
        public float JumpTimeout = 0.50f;

        [Tooltip("Time required to pass before entering the fall state. Useful for walking down stairs")]
        public float FallTimeout = 0.15f;

        [Header("Player Grounded")]
        [Tooltip("If the character is grounded or not. Not part of the CharacterController built in grounded check")]
        public bool Grounded = true;

        [Tooltip("Useful for rough ground")]
        public float GroundedOffset = -0.14f;

        [Tooltip("The radius of the grounded check. Should match the radius of the CharacterController")]
        public float GroundedRadius = 0.28f;

        [Tooltip("What layers the character uses as ground")]
        public LayerMask GroundLayers;

        [Header("Cinemachine")]
        [Tooltip("The follow target set in the Cinemachine Virtual Camera that the camera will follow")]
        public GameObject CinemachineCameraTarget;

        [Tooltip("How far in degrees can you move the camera up")]
        public float TopClamp = 70.0f;

        [Tooltip("How far in degrees can you move the camera down")]
        public float BottomClamp = -30.0f;

        [Tooltip("Additional degress to override the camera. Useful for fine tuning camera position when locked")]
        public float CameraAngleOverride = 0.0f;

        [Tooltip("For locking the camera position on all axis")]
        public bool LockCameraPosition = false;

        // cinemachine
        private float _cinemachineTargetYaw;
        private float _cinemachineTargetPitch;

        // player
        private float _speed;
        private float _animationBlend;
        private float _targetRotation = 0.0f;
        private float _rotationVelocity;
        private float _verticalVelocity;
        private float _terminalVelocity = 53.0f;

        // movement feel / crouch
        private Vector3 _moveDirection;
        private float _standHeight;
        private Vector3 _standCenter;
        private float _cameraRootHeight;
        private bool _crouchToggled;
        private bool _padCrouch;

        /// <summary>True while the character crouches (sneaks).</summary>
        public bool IsCrouching { get; private set; }

        /// <summary>The speed the character is moving at (m/s along the ground).</summary>
        public float CurrentSpeed => _speed;

        // timeout deltatime
        private float _jumpTimeoutDelta;
        private float _fallTimeoutDelta;

        // animation IDs
        private int _animIDSpeed;
        private int _animIDGrounded;
        private int _animIDJump;
        private int _animIDFreeFall;
        private int _animIDMotionSpeed;

#if ENABLE_INPUT_SYSTEM
        private PlayerInput _playerInput;
#endif
        private Animator _animator;
        private CharacterController _controller;
        private StarterAssetsInputs _input;
        private GameObject _mainCamera;

        private const float _threshold = 0.01f;

        private bool _hasAnimator;

        private bool IsCurrentDeviceMouse
        {
            get
            {
#if ENABLE_INPUT_SYSTEM
                return _playerInput.currentControlScheme == "KeyboardMouse";
#else
				return false;
#endif
            }
        }


        private void Awake()
        {
            // get a reference to our main camera
            if (_mainCamera == null)
            {
                _mainCamera = GameObject.FindGameObjectWithTag("MainCamera");
            }
        }

        private void Start()
        {
            _cinemachineTargetYaw = CinemachineCameraTarget.transform.rotation.eulerAngles.y;
            
            _animator = GetComponentInChildren<Animator>();
            _hasAnimator = _animator != null;
            _controller = GetComponent<CharacterController>();
            _input = GetComponent<StarterAssetsInputs>();
#if ENABLE_INPUT_SYSTEM
            _playerInput = GetComponent<PlayerInput>();
#else
			Debug.LogError( "Starter Assets package is missing dependencies. Please use Tools/Starter Assets/Reinstall Dependencies to fix it");
#endif

            AssignAnimationIDs();

            _standHeight = _controller.height;
            _standCenter = _controller.center;
            _moveDirection = transform.forward;
            if (CinemachineCameraTarget != null)
                _cameraRootHeight = CinemachineCameraTarget.transform.localPosition.y;

            // reset our timeouts on start
            _jumpTimeoutDelta = JumpTimeout;
            _fallTimeoutDelta = FallTimeout;
        }

        private void Update()
        {
            _animator = GetComponentInChildren<Animator>();
            _hasAnimator = _animator != null;

            JumpAndGravity();
            GroundedCheck();
            Move();
        }

        private void LateUpdate()
        {
            CameraRotation();
        }

        private void AssignAnimationIDs()
        {
            _animIDSpeed = Animator.StringToHash("Speed");
            _animIDGrounded = Animator.StringToHash("Grounded");
            _animIDJump = Animator.StringToHash("Jump");
            _animIDFreeFall = Animator.StringToHash("FreeFall");
            _animIDMotionSpeed = Animator.StringToHash("MotionSpeed");
        }

        private void GroundedCheck()
        {
            // set sphere position, with offset
            Vector3 spherePosition = new Vector3(transform.position.x, transform.position.y - GroundedOffset,
                transform.position.z);
            Grounded = Physics.CheckSphere(spherePosition, GroundedRadius, GroundLayers,
                QueryTriggerInteraction.Ignore);

            // update animator if using character
            if (_hasAnimator)
            {
                _animator.SetBool(_animIDGrounded, Grounded);
            }
        }

        private void CameraRotation()
        {
            // if there is an input and camera position is not fixed
            if (_input.look.sqrMagnitude >= _threshold && !LockCameraPosition)
            {
                //Don't multiply mouse input by Time.deltaTime;
                float deltaTimeMultiplier = IsCurrentDeviceMouse ? 1.0f : Time.deltaTime;

                _cinemachineTargetYaw += _input.look.x * deltaTimeMultiplier;
                _cinemachineTargetPitch += _input.look.y * deltaTimeMultiplier;
            }

            // clamp our rotations so our values are limited 360 degrees
            _cinemachineTargetYaw = ClampAngle(_cinemachineTargetYaw, float.MinValue, float.MaxValue);
            _cinemachineTargetPitch = ClampAngle(_cinemachineTargetPitch, BottomClamp, TopClamp);

            // Cinemachine will follow this target
            CinemachineCameraTarget.transform.rotation = Quaternion.Euler(_cinemachineTargetPitch + CameraAngleOverride,
                _cinemachineTargetYaw, 0.0f);
        }

        private void Move()
        {
            float dt = Time.deltaTime;
            UpdateCrouch(dt);

            // set target speed based on move speed, sprint speed, crouching and if a move key is pressed
            bool hasInput = _input.move != Vector2.zero;
            float targetSpeed = IsCrouching ? CrouchSpeed : _input.sprint ? SprintSpeed : MoveSpeed;
            float inputMagnitude = _input.analogMovement ? Mathf.Clamp01(_input.move.magnitude) : 1f;
            targetSpeed = hasInput ? targetSpeed * inputMagnitude : 0.0f;

            // where the input points, relative to the camera
            if (hasInput)
            {
                Vector3 inputDirection = new Vector3(_input.move.x, 0.0f, _input.move.y).normalized;
                _targetRotation = Mathf.Atan2(inputDirection.x, inputDirection.z) * Mathf.Rad2Deg +
                                  _mainCamera.transform.eulerAngles.y;

                // turn the body towards it (slower in the air)
                float smoothTime = Grounded ? RotationSmoothTime : RotationSmoothTime / Mathf.Max(0.1f, AirControl);
                float rotation = Mathf.SmoothDampAngle(transform.eulerAngles.y, _targetRotation, ref _rotationVelocity, smoothTime);
                transform.rotation = Quaternion.Euler(0.0f, rotation, 0.0f);

                // a sharp turn plants the feet: slow down until the body faces the new way
                float turn = Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.y, _targetRotation));
                if (Grounded && turn > SharpTurnAngle)
                    targetSpeed *= Mathf.Clamp01(1f - (turn - SharpTurnAngle) / Mathf.Max(1f, 180f - SharpTurnAngle));
            }

            // constant acceleration and braking: quick to start and stop, no long glide
            float rate = targetSpeed > _speed ? Acceleration : Deceleration;
            if (!Grounded)
                rate *= AirControl;
            _speed = Mathf.MoveTowards(_speed, targetSpeed, rate * dt);

            // move the way the body faces (it turns fast), so the feet never skate sideways;
            // in the air the direction only bends slowly
            Vector3 facing = transform.forward;
            facing.y = 0f;
            facing.Normalize();
            _moveDirection = Grounded
                ? facing
                : Vector3.RotateTowards(_moveDirection, facing, Mathf.PI * AirControl * dt, 0f);

            Vector3 horizontal = _moveDirection * _speed;
            // follow the ground: along slopes, not into them or off them
            if (SnapToGround && Grounded && _verticalVelocity <= 0.0f && _speed > 0.01f && GroundNormal(out Vector3 normal))
                horizontal = Vector3.ProjectOnPlane(horizontal, normal).normalized * _speed;

            // move the player
            _controller.Move(horizontal * dt + new Vector3(0.0f, _verticalVelocity, 0.0f) * dt);

            // pushing against a wall: do not keep a speed the body cannot reach
            Vector3 v = _controller.velocity;
            float actual = new Vector3(v.x, 0.0f, v.z).magnitude;
            if (Grounded && _speed > actual + 2.0f)
                _speed = Mathf.MoveTowards(_speed, actual + 2.0f, Deceleration * dt);

            // the walk / run animation plays at the speed the character really moves
            float shown = Mathf.Min(_speed, actual + 0.5f);
            _animationBlend = Mathf.Lerp(_animationBlend, shown, dt * SpeedChangeRate * 1.5f);
            if (_animationBlend < 0.01f) _animationBlend = 0f;

            if (_hasAnimator)
            {
                float blend = _animationBlend;
                float motionSpeed = 1f;
                if (IsCrouching)
                {
                    // the walk cycle, slowed down to the sneaking speed (the knees are bent by PlayerCrouchPose)
                    blend = _animationBlend > 0.05f ? MoveSpeed * Mathf.Clamp01(_animationBlend / 0.5f) : 0f;
                    motionSpeed = Mathf.Clamp(_animationBlend / Mathf.Max(0.1f, MoveSpeed), 0.35f, 1f);
                }
                else if (_animationBlend > 6f)
                {
                    // faster than the run clip: play it faster instead of sliding
                    motionSpeed = _animationBlend / 6f;
                }
                _animator.SetFloat(_animIDSpeed, blend);
                _animator.SetFloat(_animIDMotionSpeed, motionSpeed * (_input.analogMovement && hasInput ? Mathf.Max(0.5f, inputMagnitude) : 1f));
            }
        }

        /// <summary>The ground right under the feet, if it is walkable.</summary>
        private bool GroundNormal(out Vector3 normal)
        {
            normal = Vector3.up;
            float radius = _controller.radius * Mathf.Max(transform.lossyScale.x, transform.lossyScale.z) * 0.9f;
            Vector3 origin = transform.position + Vector3.up * (radius + 0.1f);
            if (!Physics.SphereCast(origin, radius, Vector3.down, out RaycastHit hit, 0.6f, GroundLayers, QueryTriggerInteraction.Ignore))
                return false;
            if (Vector3.Angle(hit.normal, Vector3.up) > _controller.slopeLimit)
                return false;
            normal = hit.normal;
            return true;
        }

        // ------------------------------------------------------------------ crouch

        private bool CrouchPressed()
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard keyboard = Keyboard.current;
            bool held = keyboard != null && (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed);
            if (CrouchToggle && keyboard != null && (keyboard.leftCtrlKey.wasPressedThisFrame || keyboard.rightCtrlKey.wasPressedThisFrame))
                _crouchToggled = !_crouchToggled;
            Gamepad pad = Gamepad.current;
            if (pad != null && pad.leftStickButton.wasPressedThisFrame)
                _padCrouch = !_padCrouch;
            if (_input.sprint)
            {
                _padCrouch = false;
                _crouchToggled = false;
            }
            return (CrouchToggle ? _crouchToggled : held) || _padCrouch;
#else
            return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
#endif
        }

        private void UpdateCrouch(float dt)
        {
            bool want = CrouchPressed();
            if (want && !IsCrouching && Grounded)
                SetCrouch(true);
            else if (!want && IsCrouching && RoomToStand())
                SetCrouch(false);

            if (CinemachineCameraTarget != null)
            {
                Vector3 local = CinemachineCameraTarget.transform.localPosition;
                float target = _cameraRootHeight - (IsCrouching ? CrouchCameraDrop : 0.0f);
                local.y = Mathf.MoveTowards(local.y, target, 2.5f * dt);
                CinemachineCameraTarget.transform.localPosition = local;
            }
        }

        private void SetCrouch(bool crouch)
        {
            IsCrouching = crouch;
            float height = crouch ? _standHeight * CrouchHeightFactor : _standHeight;
            _controller.height = height;
            _controller.center = new Vector3(_standCenter.x, _standCenter.y - (_standHeight - height) * 0.5f, _standCenter.z);
        }

        /// <summary>Nothing above a crouching character where its head would go when standing up.</summary>
        private bool RoomToStand()
        {
            float scale = Mathf.Max(0.01f, transform.lossyScale.y);
            float radius = _controller.radius * Mathf.Max(transform.lossyScale.x, transform.lossyScale.z) * 0.95f;
            Vector3 low = transform.position + Vector3.up * (_controller.height * scale - radius);
            Vector3 high = transform.position + Vector3.up * (_standHeight * scale - radius);
            if (high.y <= low.y)
                return true;
            const int notWater = ~(1 << 4);
            foreach (Collider c in Physics.OverlapCapsule(low, high, radius, notWater, QueryTriggerInteraction.Ignore))
                if (c.transform != transform && !c.transform.IsChildOf(transform))
                    return false;
            return true;
        }

        private void JumpAndGravity()
        {
            if (Grounded)
            {
                // reset the fall timeout timer
                _fallTimeoutDelta = FallTimeout;

                // update animator if using character
                if (_hasAnimator)
                {
                    _animator.SetBool(_animIDJump, false);
                    _animator.SetBool(_animIDFreeFall, false);
                }

                // stop our velocity dropping infinitely when grounded
                if (_verticalVelocity < 0.0f)
                {
                    _verticalVelocity = -2f;
                }

                // Jump (a crouching character stands up first, if there is room)
                if (_input.jump && _jumpTimeoutDelta <= 0.0f && IsCrouching)
                {
                    if (RoomToStand())
                        SetCrouch(false);
                    else
                        _input.jump = false;
                }
                if (_input.jump && _jumpTimeoutDelta <= 0.0f)
                {
                    // the square root of H * -2 * G = how much velocity needed to reach desired height
                    _verticalVelocity = Mathf.Sqrt(JumpHeight * -2f * Gravity);

                    // update animator if using character
                    if (_hasAnimator)
                    {
                        _animator.SetBool(_animIDJump, true);
                    }
                }

                // jump timeout
                if (_jumpTimeoutDelta >= 0.0f)
                {
                    _jumpTimeoutDelta -= Time.deltaTime;
                }
            }
            else
            {
                // reset the jump timeout timer
                _jumpTimeoutDelta = JumpTimeout;

                // fall timeout
                if (_fallTimeoutDelta >= 0.0f)
                {
                    _fallTimeoutDelta -= Time.deltaTime;
                }
                else
                {
                    // update animator if using character
                    if (_hasAnimator)
                    {
                        _animator.SetBool(_animIDFreeFall, true);
                    }
                }

                // if we are not grounded, do not jump
                _input.jump = false;
            }

            // apply gravity over time if under terminal (multiply by delta time twice to linearly speed up over time)
            if (_verticalVelocity < _terminalVelocity)
            {
                _verticalVelocity += Gravity * Time.deltaTime;
            }
        }

        private static float ClampAngle(float lfAngle, float lfMin, float lfMax)
        {
            if (lfAngle < -360f) lfAngle += 360f;
            if (lfAngle > 360f) lfAngle -= 360f;
            return Mathf.Clamp(lfAngle, lfMin, lfMax);
        }

        private void OnDrawGizmosSelected()
        {
            Color transparentGreen = new Color(0.0f, 1.0f, 0.0f, 0.35f);
            Color transparentRed = new Color(1.0f, 0.0f, 0.0f, 0.35f);

            if (Grounded) Gizmos.color = transparentGreen;
            else Gizmos.color = transparentRed;

            // when selected, draw a gizmo in the position of, and matching radius of, the grounded collider
            Gizmos.DrawSphere(
                new Vector3(transform.position.x, transform.position.y - GroundedOffset, transform.position.z),
                GroundedRadius);
        }

        private void OnFootstep(AnimationEvent animationEvent)
        {
            if (ExternalFootsteps) return;
            if (animationEvent.animatorClipInfo.weight > 0.5f)
            {
                if (FootstepAudioClips.Length > 0)
                {
                    var index = Random.Range(0, FootstepAudioClips.Length);
                    AudioSource.PlayClipAtPoint(FootstepAudioClips[index], transform.TransformPoint(_controller.center), FootstepAudioVolume);
                }
            }
        }

        private void OnLand(AnimationEvent animationEvent)
        {
            if (ExternalFootsteps) return;
            if (animationEvent.animatorClipInfo.weight > 0.5f)
            {
                AudioSource.PlayClipAtPoint(LandingAudioClip, transform.TransformPoint(_controller.center), FootstepAudioVolume);
            }
        }
    }
}