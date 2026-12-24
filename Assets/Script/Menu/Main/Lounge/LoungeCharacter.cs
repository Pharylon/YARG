using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UniVRM10;
using YARG.Core.Chart;
using YARG.Helpers.Extensions;
using YARG.Venue.Characters;
using Random = UnityEngine.Random;

namespace YARG.Menu.Main
{
    /// <summary>
    /// Poses a humanoid character in a <see cref="LoungeSeat"/> and keeps them idling there: breathing, looking around
    /// and nodding along. Works from the character's own proportions, so any body fits any seat.
    /// </summary>
    // After the game's own scripts and before Vrm10Instance (11000), whose spring bones follow this pose
    [DefaultExecutionOrder(10000)]
    public class LoungeCharacter : MonoBehaviour
    {
        // The body the seats were laid out for: height of the hip joint above the floor
        private const float REFERENCE_HIP_HEIGHT = 0.92f;

        // Measured on that body, in metres
        private const float HIP_JOINT_ABOVE_SEAT = 0.10f;
        private const float THIGH_RADIUS         = 0.085f;
        private const float HEEL_TO_BALL         = 0.13f;
        private const float WRIST_TO_PALM        = 0.07f;
        private const float WRIST_ABOVE_PALM     = 0.035f;

        // Share of its full length a limb may use, so that knees and elbows never lock
        private const float MAX_REACH = 0.985f;

        // Where along the thigh a hand rests, from the hip to the knee
        private const float HAND_ON_THIGH = 0.68f;

        private const float FAST_TEMPO = 135f;

        private struct Bone
        {
            public Transform  Transform;
            public Quaternion Rest;
            public Vector3    RestPosition;

            public bool Exists => Transform != null;
        }

        private struct Limb
        {
            public Bone    Upper;
            public Bone    Lower;
            public Bone    End;
            public float   UpperLength;
            public float   LowerLength;
            public Vector3 UpperDirection;
            public Vector3 LowerDirection;

            // The way the knee or elbow points in the T-pose
            public Vector3 RestPole;

            public float Reach => (UpperLength + LowerLength) * MAX_REACH;
        }

        private LoungeBackground _lounge;
        private LoungeSeat       _seat;
        private Animator         _animator;
        private Vrm10Instance    _vrm;

        private VRMCharacter       _singer;
        private List<LipsyncEvent> _lipsync;
        private double?            _lastSungTime;

        private Bone _hips;
        private Bone[] _spineJoints;
        private Bone _neck;
        private Bone _head;
        private Bone _leftShoulder;
        private Bone _rightShoulder;
        private Limb _leftLeg;
        private Limb _rightLeg;
        private Bone _leftToes;
        private Bone _rightToes;
        private Limb _leftArm;
        private Limb _rightArm;

        private float _scale;
        private float _hipJointAboveSeat;
        private float _recline;
        private float _seed;

        private Vector2 _look;
        private Vector2 _lookVelocity;
        private Vector3 _lookTarget;
        private float   _nextLookTime;
        private float   _nextBlinkTime;
        private float   _groove;
        private float   _nodStrength;
        private float   _nextNodChangeTime;

        public bool IsNodding { get; private set; }

        public Vector3 HeadPosition => _head.Transform.position;

        public void Initialize(LoungeBackground lounge, LoungeSeat seat, Animator animator)
        {
            _lounge = lounge;
            _seat = seat;
            _animator = animator;
            _vrm = GetComponent<Vrm10Instance>();
            _seed = Random.Range(0f, 1000f);
            _nextBlinkTime = Time.time + Random.Range(1f, 4f);
            _nextNodChangeTime = Time.time + Random.Range(2f, 20f);

            if (_seat.Type == VenueCharacter.CharacterType.Vocals && TryGetComponent(out _singer))
            {
                _singer.InitializeExpressions();
            }

            if (!IsInTPose())
            {
                RestoreTPose();
            }

            CaptureRestPose();
            CurlFingers();

            // The bounds of a skinned mesh are those of its T-pose otherwise
            foreach (var skinnedMesh in GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                skinnedMesh.updateWhenOffscreen = true;
            }

            _lookTarget = _lounge.CameraMount.position;
            Pose(0f);
            FitSeatToBody();
        }

        private void LateUpdate()
        {
            Pose(Time.deltaTime);
            SingAlong();
            Blink();
        }

        // Some characters are saved in the middle of an animation
        private bool IsInTPose()
        {
            const float MAX_DEGREES_OFF = 20f;

            var shoulder = _animator.GetBoneTransform(HumanBodyBones.LeftUpperArm).position;
            var elbow = _animator.GetBoneTransform(HumanBodyBones.LeftLowerArm).position;
            var wrist = _animator.GetBoneTransform(HumanBodyBones.LeftHand).position;
            var left = -transform.right;
            return Vector3.Angle(elbow - shoulder, left) < MAX_DEGREES_OFF &&
                Vector3.Angle(wrist - elbow, left) < MAX_DEGREES_OFF;
        }

        private void RestoreTPose()
        {
            var tPoseRotations = new Dictionary<string, Quaternion>();
            foreach (var skeletonBone in _animator.avatar.humanDescription.skeleton)
            {
                tPoseRotations[skeletonBone.name] = skeletonBone.rotation;
            }

            for (var humanBone = HumanBodyBones.Hips; humanBone < HumanBodyBones.LastBone; humanBone++)
            {
                var bone = _animator.GetBoneTransform(humanBone);
                if (bone != null && tPoseRotations.TryGetValue(bone.name, out var rotation))
                {
                    bone.localRotation = rotation;
                }
            }
        }

        private void CaptureRestPose()
        {
            _hips = CaptureBone(HumanBodyBones.Hips);
            _spineJoints = new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest }
                .Select(CaptureBone)
                .Where(bone => bone.Exists)
                .ToArray();
            _neck = CaptureBone(HumanBodyBones.Neck);
            _head = CaptureBone(HumanBodyBones.Head);
            _leftShoulder = CaptureBone(HumanBodyBones.LeftShoulder);
            _rightShoulder = CaptureBone(HumanBodyBones.RightShoulder);

            _leftLeg = CaptureLimb(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
                Vector3.forward);
            _rightLeg = CaptureLimb(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg,
                HumanBodyBones.RightFoot, Vector3.forward);
            _leftToes = CaptureBone(HumanBodyBones.LeftToes);
            _rightToes = CaptureBone(HumanBodyBones.RightToes);
            _leftArm = CaptureLimb(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
                Vector3.back);
            _rightArm = CaptureLimb(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm,
                HumanBodyBones.RightHand, Vector3.back);

            _scale = _leftLeg.Upper.RestPosition.y / REFERENCE_HIP_HEIGHT;
            _hipJointAboveSeat = HIP_JOINT_ABOVE_SEAT * _scale;
            _recline = _seat.Recline;
        }

        private Bone CaptureBone(HumanBodyBones humanBone)
        {
            var bone = _animator.GetBoneTransform(humanBone);
            if (bone == null)
            {
                return default;
            }

            var toCharacter = Quaternion.Inverse(transform.rotation);
            return new Bone
            {
                Transform = bone,
                Rest = toCharacter * bone.rotation,
                RestPosition = toCharacter * (bone.position - transform.position),
            };
        }

        private Limb CaptureLimb(HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones end, Vector3 restPole)
        {
            var limb = new Limb
            {
                Upper = CaptureBone(upper),
                Lower = CaptureBone(lower),
                End = CaptureBone(end),
                RestPole = restPole,
            };

            var upperVector = limb.Lower.RestPosition - limb.Upper.RestPosition;
            var lowerVector = limb.End.RestPosition - limb.Lower.RestPosition;
            limb.UpperLength = upperVector.magnitude;
            limb.LowerLength = lowerVector.magnitude;
            limb.UpperDirection = upperVector.normalized;
            limb.LowerDirection = lowerVector.normalized;
            return limb;
        }

        private void CurlFingers()
        {
            CurlHand(HumanBodyBones.LeftIndexProximal, _leftArm.LowerDirection);
            CurlHand(HumanBodyBones.RightIndexProximal, _rightArm.LowerDirection);
        }

        private void CurlHand(HumanBodyBones indexProximal, Vector3 fingerDirection)
        {
            const int FINGERS = 4;
            const int JOINTS = 3;

            // Relaxed fingers curl more towards the little finger
            const float FIRST_FINGER_CURL = 14f;
            const float CURL_PER_FINGER = 4f;

            var curlAxis = Vector3.Cross(fingerDirection, Vector3.down).normalized;
            for (int finger = 0; finger < FINGERS; finger++)
            {
                for (int joint = 0; joint < JOINTS; joint++)
                {
                    var bone = _animator.GetBoneTransform(indexProximal + finger * JOINTS + joint);
                    if (bone == null)
                    {
                        continue;
                    }

                    bone.Rotate(transform.rotation * curlAxis, FIRST_FINGER_CURL + CURL_PER_FINGER * finger,
                        Space.World);
                }
            }
        }

        // Bodies and clothes differ in thickness by more than a cushion gives
        private void FitSeatToBody()
        {
            // Leaning back moves the contact point a little, so once is not enough
            const int PASSES = 2;

            for (int i = 0; i < PASSES; i++)
            {
                var bodySurface = GetBodySurface();
                RestOnSeat(bodySurface);
                if (_seat.Backrest != null)
                {
                    LeanOnBackrest(bodySurface);
                }

                Pose(0f);
            }
        }

        private List<Vector3> GetBodySurface()
        {
            var surface = new List<Vector3>();
            var vertices = new List<Vector3>();
            var bakedMesh = new Mesh();
            foreach (var skinnedMesh in GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                skinnedMesh.BakeMesh(bakedMesh, true);
                bakedMesh.GetVertices(vertices);
                var toWorld = skinnedMesh.transform.localToWorldMatrix;
                foreach (var vertex in vertices)
                {
                    surface.Add(toWorld.MultiplyPoint3x4(vertex));
                }
            }

            Destroy(bakedMesh);
            return surface;
        }

        private void RestOnSeat(List<Vector3> bodySurface)
        {
            const float CUSHION_GIVES = 0.015f;

            // The part of the body that carries the weight, around the point between the hip joints
            const float HALF_WIDTH = 0.14f;
            const float BEHIND = 0.12f;
            const float IN_FRONT = 0.10f;

            // Of the reference body's thickness, so that a tail or a long coat does not lift anyone off the seat
            const float MIN_THICKNESS = 0.6f;
            const float MAX_THICKNESS = 1.9f;

            var toSitter = Quaternion.Inverse(transform.rotation);
            var hipCenter = (_leftLeg.Upper.Transform.position + _rightLeg.Upper.Transform.position) / 2f;
            float thickness = 0f;
            foreach (var point in bodySurface)
            {
                var offset = toSitter * (point - hipCenter);
                if (Mathf.Abs(offset.x) < HALF_WIDTH * _scale && offset.z > -BEHIND * _scale &&
                    offset.z < IN_FRONT * _scale)
                {
                    thickness = Mathf.Max(thickness, -offset.y);
                }
            }

            float referenceThickness = HIP_JOINT_ABOVE_SEAT * _scale;
            _hipJointAboveSeat = Mathf.Clamp(thickness, referenceThickness * MIN_THICKNESS,
                referenceThickness * MAX_THICKNESS) - CUSHION_GIVES;
        }

        private void LeanOnBackrest(List<Vector3> bodySurface)
        {
            const float CUSHION_GIVES = 0.02f;
            const float HALF_WIDTH = 0.10f;
            const float MAX_ADJUSTMENT = 18f;

            var toSitter = Quaternion.Inverse(transform.rotation);
            var hips = _hips.Transform.position;
            var neck = toSitter * ((_neck.Exists ? _neck : _head).Transform.position - hips);
            float gap = float.MaxValue;
            float contactHeight = neck.y;
            foreach (var point in bodySurface)
            {
                var offset = toSitter * (point - hips);
                if (Mathf.Abs(offset.x - neck.x) > HALF_WIDTH * _scale || offset.y < neck.y / 2f || offset.y > neck.y)
                {
                    continue;
                }

                float distance = Vector3.Dot(point - _seat.Backrest.position, _seat.Backrest.forward);
                if (distance < gap)
                {
                    gap = distance;
                    contactHeight = offset.y;
                }
            }

            float recline = _recline + Mathf.Atan2(gap + CUSHION_GIVES, contactHeight) * Mathf.Rad2Deg;
            _recline = Mathf.Clamp(recline, _seat.Recline - MAX_ADJUSTMENT, _seat.Recline + MAX_ADJUSTMENT);
        }

        private void Pose(float deltaTime)
        {
            UpdateGroove(deltaTime);
            UpdateNodding(deltaTime);
            float nod = GetNod();
            UpdateLook(deltaTime);

            var facing = Quaternion.Euler(0f, _seat.transform.eulerAngles.y, 0f);
            transform.rotation = facing;

            float leftHandLift = _seat.HandTap * GetHandLift(_lounge.Song.LeftDrumHits, 1f, 0.5f);
            float rightHandLift = _seat.HandTap * GetHandLift(_lounge.Song.RightDrumHits, 2f, 0f);

            var chestRotation = PoseTorso(facing, nod);
            PoseShoulders(chestRotation, leftHandLift, rightHandLift);
            PoseHead(facing, chestRotation, nod);

            PoseLeg(_leftLeg, _leftToes, _seat.LeftFoot, facing, -1f, _seat.FootTap * GetTap(1f, 0f));
            PoseLeg(_rightLeg, _rightToes, _seat.RightFoot, facing, 1f, 0f);

            PoseArm(_leftArm, _leftLeg, _seat.LeftHand, _seat.LeftHandRest, facing, -1f, leftHandLift);
            PoseArm(_rightArm, _rightLeg, _seat.RightHand, _seat.RightHandRest, facing, 1f, rightHandLift);
        }

        private float Wander(float speed, float offset)
        {
            return Mathf.PerlinNoise(Time.time * speed + _seed, offset) * 2f - 1f;
        }

        // Everyone drifts in and out of tapping along on their own
        private void UpdateGroove(float deltaTime)
        {
            const float FADE_SPEED = 0.8f;

            float interest = Mathf.SmoothStep(0f, 1f, Mathf.PerlinNoise(Time.time * 0.06f + _seed, 7f) * 2.6f - 0.45f);
            float target = _lounge.Song.QuarterNotes.HasValue ? interest : 0f;
            _groove = Mathf.MoveTowards(_groove, target, FADE_SPEED * deltaTime);
        }

        private void UpdateNodding(float deltaTime)
        {
            const float FADE_SPEED = 0.6f;

            if (Time.time >= _nextNodChangeTime)
            {
                IsNodding = !IsNodding && _seat.Nod > 0f && _lounge.CanStartNodding();
                _nextNodChangeTime = Time.time + (IsNodding ? Random.Range(5f, 10f) : Random.Range(10f, 26f));
            }

            float target = IsNodding && _lounge.Song.QuarterNotes.HasValue ? 1f : 0f;
            _nodStrength = Mathf.MoveTowards(_nodStrength, target, FADE_SPEED * deltaTime);
        }

        // 0 between beats, 1 on them
        private float GetNod()
        {
            if (_lounge.Song.QuarterNotes is not { } quarterNotes)
            {
                return 0f;
            }

            double beats = _lounge.Song.Tempo > FAST_TEMPO ? quarterNotes / 2 : quarterNotes;
            float phase = (float) (beats - Math.Floor(beats));
            return _nodStrength * (0.5f + 0.5f * Mathf.Cos(phase * 2f * Mathf.PI));
        }

        // Up between the hits, down on them
        private float GetTap(float hitsPerBeat, float offset)
        {
            if (_lounge.Song.QuarterNotes is not { } quarterNotes)
            {
                return 0f;
            }

            double hits = (_lounge.Song.Tempo > FAST_TEMPO ? quarterNotes / 2 : quarterNotes) * hitsPerBeat + offset;
            float phase = (float) (hits - Math.Floor(hits));
            return _groove * Mathf.Pow(Mathf.Sin(phase * Mathf.PI), 2f);
        }

        private float GetHandLift(double[] drumHits, float hitsPerBeat, float offset)
        {
            bool hasDrumPart = _lounge.Song.LeftDrumHits.Length > 0 || _lounge.Song.RightDrumHits.Length > 0;
            return hasDrumPart ? GetDrumStroke(drumHits) : GetTap(hitsPerBeat, offset);
        }

        // At rest until just before a hit, then up and down onto it
        private float GetDrumStroke(double[] hits)
        {
            const double MAX_STROKE_SECONDS = 0.32;

            // Above 1 the hand rises slower than it falls
            const float SNAP = 1.6f;

            // Fast hits leave less room to lift the hand
            const float MIN_HEIGHT = 0.4f;

            if (_lounge.Song.Time is not { } time)
            {
                return 0f;
            }

            int index = Array.BinarySearch(hits, time);
            int nextHit = index < 0 ? ~index : index;
            if (nextHit >= hits.Length)
            {
                return 0f;
            }

            double sinceLastHit = nextHit > 0 ? hits[nextHit] - hits[nextHit - 1] : MAX_STROKE_SECONDS;
            double stroke = Math.Min(sinceLastHit, MAX_STROKE_SECONDS);
            float progress = Mathf.Clamp01((float) (1 - (hits[nextHit] - time) / stroke));
            float height = Mathf.Lerp(MIN_HEIGHT, 1f, (float) (stroke / MAX_STROKE_SECONDS));
            return height * Mathf.Sin(Mathf.Pow(progress, SNAP) * Mathf.PI);
        }

        private void UpdateLook(float deltaTime)
        {
            const float MAX_YAW = 60f;
            const float MAX_PITCH = 22f;
            const float SMOOTH_TIME = 0.35f;

            if (Time.time >= _nextLookTime)
            {
                _nextLookTime = Time.time + Random.Range(2.5f, 8f);
                _lookTarget = PickLookTarget();
            }

            var toTarget = Quaternion.Inverse(transform.rotation) * (_lookTarget - _head.Transform.position);
            float yaw = Mathf.Atan2(toTarget.x, toTarget.z) * Mathf.Rad2Deg;
            float pitch = -Mathf.Atan2(toTarget.y, new Vector2(toTarget.x, toTarget.z).magnitude) * Mathf.Rad2Deg;
            var target = new Vector2(Mathf.Clamp(yaw, -MAX_YAW, MAX_YAW), Mathf.Clamp(pitch, -MAX_PITCH, MAX_PITCH));
            target.x = TurnFaceFromCamera(target.x);

            _look = deltaTime > 0f
                ? Vector2.SmoothDamp(_look, target, ref _lookVelocity, SMOOTH_TIME, Mathf.Infinity, deltaTime)
                : target;
        }

        // Someone in the foreground staring out of the screen breaks the scene
        private float TurnFaceFromCamera(float yaw)
        {
            // What the head wanders by itself
            const float WANDER_DEGREES = 4f;
            const float THREE_QUARTER_VIEW = 45f;
            const float SLIGHTLY_TURNED = 25f;

            float minDegreesFromCamera;
            switch (_seat.Type)
            {
                case VenueCharacter.CharacterType.Vocals:
                    minDegreesFromCamera = THREE_QUARTER_VIEW + WANDER_DEGREES;
                    break;
                case VenueCharacter.CharacterType.Drums:
                    minDegreesFromCamera = SLIGHTLY_TURNED + WANDER_DEGREES;
                    break;
                default:
                    return yaw;
            }

            var toCamera = Quaternion.Inverse(transform.rotation) *
                (_lounge.CameraMount.position - _head.Transform.position);
            float cameraYaw = Mathf.Atan2(toCamera.x, toCamera.z) * Mathf.Rad2Deg;
            float awayFromCamera = cameraYaw > 0f ? -1f : 1f;
            float degreesFromCamera = Mathf.DeltaAngle(cameraYaw, yaw) * awayFromCamera;
            return degreesFromCamera < minDegreesFromCamera
                ? cameraYaw + awayFromCamera * minDegreesFromCamera
                : yaw;
        }

        private Vector3 PickLookTarget()
        {
            const float LOOK_AT_CAMERA_CHANCE = 0.3f;
            const float LOOK_AT_FRIEND_CHANCE = 0.45f;

            float roll = Random.value;
            if (roll < LOOK_AT_CAMERA_CHANCE)
            {
                return _lounge.CameraMount.position;
            }

            var friend = _lounge.Characters.Count > 0
                ? _lounge.Characters[Random.Range(0, _lounge.Characters.Count)]
                : null;
            if (roll < LOOK_AT_CAMERA_CHANCE + LOOK_AT_FRIEND_CHANCE && friend != null && friend != this)
            {
                return friend.HeadPosition;
            }

            // Into the room, a little down
            return _head.Transform.position + _seat.transform.rotation *
                Quaternion.Euler(Random.Range(0f, 18f), Random.Range(-35f, 35f), 0f) * Vector3.forward * 2f;
        }

        private Quaternion PoseTorso(Quaternion facing, float nod)
        {
            const float BREATHS_PER_SECOND = 0.24f;
            const float BREATH_DEGREES = 1.1f;
            const float SWAY_DEGREES = 2.2f;
            const float NOD_IN_CHEST_DEGREES = 1.6f;

            float breath = Mathf.Sin((Time.time * BREATHS_PER_SECOND + _seed) * 2f * Mathf.PI) * BREATH_DEGREES;

            _hips.Transform.position = _seat.transform.position + Vector3.up * _hipJointAboveSeat +
                facing * (_hips.RestPosition - HipCenter()).WithX(0f);

            var pelvis = Quaternion.Euler(-_recline, 0f, Wander(0.05f, 1f) * 0.6f);
            SetRotation(_hips, facing * pelvis);

            var turn = Quaternion.Euler(
                _seat.Slouch - breath + nod * NOD_IN_CHEST_DEGREES,
                _seat.ChestTurn + Wander(0.07f, 2f) * SWAY_DEGREES,
                Wander(0.09f, 3f) * SWAY_DEGREES - _seat.Lean);

            var chest = pelvis;
            for (int i = 0; i < _spineJoints.Length; i++)
            {
                chest = pelvis * Quaternion.Slerp(Quaternion.identity, turn, (i + 1f) / _spineJoints.Length);
                SetRotation(_spineJoints[i], facing * chest);
            }

            return facing * chest;
        }

        private void PoseShoulders(Quaternion chestRotation, float leftHandLift, float rightHandLift)
        {
            const float DEGREES_PER_METRE_OF_LIFT = 90f;

            SetRotation(_leftShoulder,
                chestRotation * Quaternion.Euler(0f, 0f, -leftHandLift * DEGREES_PER_METRE_OF_LIFT));
            SetRotation(_rightShoulder,
                chestRotation * Quaternion.Euler(0f, 0f, rightHandLift * DEGREES_PER_METRE_OF_LIFT));
        }

        private Vector3 HipCenter()
        {
            return (_leftLeg.Upper.RestPosition + _rightLeg.Upper.RestPosition) / 2f;
        }

        private void PoseHead(Quaternion facing, Quaternion chestRotation, float nod)
        {
            const float TILT_DEGREES = 4f;
            const float SHARE_OF_LEAN = 0.5f;

            var head = facing * Quaternion.Euler(_look.y + Wander(0.13f, 4f) * 2f + (nod - 0.4f * _nodStrength) * _seat.Nod,
                _look.x + Wander(0.11f, 5f) * 3f, Wander(0.08f, 6f) * TILT_DEGREES - _seat.Lean * SHARE_OF_LEAN);

            SetRotation(_neck, Quaternion.Slerp(chestRotation, head, 0.45f));
            SetRotation(_head, head);
        }

        private void PoseLeg(Limb leg, Bone toes, Transform anchor, Quaternion facing, float side, float heelLift)
        {
            // The heel lifts around the ball of the foot, which stays where it is
            var ball = toes.Exists
                ? new Vector3(0f, toes.RestPosition.y, toes.RestPosition.z - leg.End.RestPosition.z)
                : Vector3.forward * (HEEL_TO_BALL * _scale);
            var footRotation = anchor.rotation * Quaternion.Euler(heelLift, 0f, 0f);
            var ankle = anchor.position + anchor.rotation * ball +
                footRotation * (Vector3.up * leg.End.RestPosition.y - ball);
            ankle = PullIntoReach(leg.Upper.Transform.position, ankle, leg.Reach);

            var pole = facing * new Vector3(side * _seat.KneeSpread, 1f, 0.35f);
            Bend(leg, ankle, pole);
            SetRotation(leg.End, footRotation);
            SetRotation(toes, anchor.rotation);
        }

        // Short legs bring the foot closer along the floor instead of lifting it
        private static Vector3 PullIntoReach(Vector3 hip, Vector3 ankle, float reach)
        {
            var offset = ankle - hip;
            if (offset.magnitude <= reach || Mathf.Abs(offset.y) >= reach)
            {
                return ankle;
            }

            var horizontal = offset.WithY(0f).normalized * Mathf.Sqrt(reach * reach - offset.y * offset.y);
            return hip + horizontal.WithY(offset.y);
        }

        private void PoseArm(Limb arm, Limb leg, Transform anchor, LoungeSeat.HandRest rest, Quaternion facing,
            float side, float lift)
        {
            Vector3 palm;
            Quaternion handRotation;
            if (rest == LoungeSeat.HandRest.Thigh)
            {
                var hip = leg.Upper.Transform.position;
                var knee = leg.Lower.Transform.position;
                var thigh = (knee - hip).normalized;
                var outOfThigh = Vector3.ProjectOnPlane(Vector3.up, thigh).normalized;
                palm = Vector3.Lerp(hip, knee, HAND_ON_THIGH) + outOfThigh * (THIGH_RADIUS * _scale);

                // Fingers point along the thigh and a little inwards
                handRotation = Quaternion.LookRotation(thigh - facing * Vector3.right * (side * 0.45f), outOfThigh);
            }
            else
            {
                palm = anchor.position;
                handRotation = anchor.rotation;
            }

            handRotation *= Quaternion.Euler(-lift * 350f, 0f, 0f);
            var wrist = palm + handRotation *
                new Vector3(0f, WRIST_ABOVE_PALM * _scale, -WRIST_TO_PALM * _scale) + Vector3.up * (lift * 0.5f);

            var pole = facing * new Vector3(side * 0.55f, -0.6f, -0.6f);
            Bend(arm, wrist, pole);
            PlaceHand(arm, handRotation);
        }

        private void PlaceHand(Limb arm, Quaternion handRotation)
        {
            const float FOREARM_SHARE_OF_TWIST = 0.6f;

            var forearm = arm.Lower.Transform;
            var direction = (arm.End.Transform.position - forearm.position).normalized;
            var forearmUp = forearm.rotation * Quaternion.Inverse(arm.Lower.Rest) * Vector3.up;
            float twist = Vector3.SignedAngle(Vector3.ProjectOnPlane(forearmUp, direction),
                Vector3.ProjectOnPlane(handRotation * Vector3.up, direction), direction);
            forearm.rotation = Quaternion.AngleAxis(twist * FOREARM_SHARE_OF_TWIST, direction) * forearm.rotation;

            // In the T-pose the fingers point along the forearm and the back of the hand faces up
            var restHand = Quaternion.LookRotation(arm.LowerDirection, Vector3.up);
            SetRotation(arm.End, handRotation * Quaternion.Inverse(restHand));
        }

        private static void Bend(Limb limb, Vector3 target, Vector3 pole)
        {
            var start = limb.Upper.Transform.position;
            var toTarget = target - start;
            float distance = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(limb.UpperLength - limb.LowerLength) + 0.01f,
                limb.Reach);
            var direction = toTarget.normalized;
            var bendDirection = Vector3.ProjectOnPlane(pole, direction).normalized;

            float along = (distance * distance + limb.UpperLength * limb.UpperLength -
                limb.LowerLength * limb.LowerLength) / (2f * distance);
            float sideways = Mathf.Sqrt(Mathf.Max(limb.UpperLength * limb.UpperLength - along * along, 0f));
            var joint = start + direction * along + bendDirection * sideways;

            Aim(limb.Upper, limb.UpperDirection, limb.RestPole, joint - start, bendDirection);
            Aim(limb.Lower, limb.LowerDirection, limb.RestPole, start + direction * distance - joint, bendDirection);
        }

        private static void Aim(Bone bone, Vector3 restDirection, Vector3 restPole, Vector3 direction, Vector3 pole)
        {
            var rest = Quaternion.LookRotation(restDirection, restPole);
            SetRotation(bone, Quaternion.LookRotation(direction, pole) * Quaternion.Inverse(rest));
        }

        /// <param name="fromTPose">The rotation, in world space, that takes the T-pose to the wanted pose.</param>
        private static void SetRotation(Bone bone, Quaternion fromTPose)
        {
            if (bone.Exists)
            {
                bone.Transform.rotation = fromTPose * bone.Rest;
            }
        }

        private void SingAlong()
        {
            if (_singer == null)
            {
                return;
            }

            double? time = _lounge.Song.Time;
            bool hasJumpedBack = time < _lastSungTime;
            if (_lipsync != _lounge.Song.LeadLipsync || hasJumpedBack)
            {
                _lipsync = _lounge.Song.LeadLipsync;
                _singer.ResetExpressions();
                PickLinesToSing();
            }

            if (time.HasValue)
            {
                _singer.ProcessLipsync(time.Value);
            }
            else if (_lastSungTime.HasValue)
            {
                _singer.ResetExpressions();
            }

            _lastSungTime = time;
        }

        private void PickLinesToSing()
        {
            // Quiet for most of the song, but never for long
            const int MIN_QUIET_LINES = 2;
            const int MAX_QUIET_LINES = 3;

            var lines = _lounge.Song.LeadLines;
            var sungLines = new List<PerformerEvent>();
            for (int i = Random.Range(0, MAX_QUIET_LINES);
                i < lines.Length;
                i += 1 + Random.Range(MIN_QUIET_LINES, MAX_QUIET_LINES + 1))
            {
                var (start, end) = lines[i];
                sungLines.Add(new PerformerEvent(PerformerEventType.Singalong, Performer.Vocals, start, end - start, 0, 0));
            }

            // Without any sung lines the lipsync would play from start to end
            bool isSinging = _lipsync != null && sungLines.Count > 0;
            _singer.InitializeLipsync(isSinging ? _lipsync : new List<LipsyncEvent>(), sungLines);
        }

        private void Blink()
        {
            const float BLINK_SECONDS = 0.16f;

            if (_vrm == null)
            {
                return;
            }

            float sinceBlink = Time.time - _nextBlinkTime;
            float closed = sinceBlink > 0f ? Mathf.Sin(Mathf.Clamp01(sinceBlink / BLINK_SECONDS) * Mathf.PI) : 0f;
            _vrm.Runtime.Expression.SetWeight(ExpressionKey.Blink, closed);

            if (sinceBlink > BLINK_SECONDS)
            {
                _nextBlinkTime = Time.time + Random.Range(1.5f, 5.5f);
            }
        }
    }
}
