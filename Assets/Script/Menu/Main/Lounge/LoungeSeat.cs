using UnityEngine;
using YARG.Venue.Characters;

namespace YARG.Menu.Main
{
    /// <summary>
    /// A place in a menu lounge where one band member sits. Authored in the lounge's bundle; its forward axis is the
    /// way the sitter's pelvis faces and its position is the point of the cushion under them.
    /// </summary>
    public class LoungeSeat : MonoBehaviour
    {
        public enum HandRest
        {
            Anchor,
            Thigh,
        }

        public VenueCharacter.CharacterType Type;

        [Tooltip("Degrees the pelvis leans back. With a backrest, adjusted until the sitter's shoulders touch it.")]
        public float Recline = 15f;
        [Tooltip("Degrees the spine curls forward again between the pelvis and the neck.")]
        public float Slouch = 12f;
        [Tooltip("Degrees the chest turns relative to the pelvis. Positive is to the sitter's right.")]
        public float ChestTurn;
        [Tooltip("Degrees the spine leans sideways. Positive is to the sitter's right.")]
        public float Lean;
        [Tooltip("How far the knees fall outwards.")]
        public float KneeSpread = 0.2f;

        [Tooltip("A point on the surface behind the sitter, facing them. None when there is nothing to lean on.")]
        public Transform Backrest;

        [Header("Anchors: heel on the floor, toes forward")]
        public Transform LeftFoot;
        public Transform RightFoot;

        [Header("Anchors: palm on the surface, fingers forward")]
        public Transform LeftHand;
        public Transform RightHand;
        public HandRest LeftHandRest;
        public HandRest RightHandRest;

        [Header("Behaviour")]
        [Tooltip("Metres the hands lift when they tap along with the song. Zero keeps them still.")]
        public float HandTap;
        [Tooltip("Degrees the left heel lifts off the ball of the foot when it taps along with the song.")]
        public float FootTap;
        [Tooltip("Degrees of the head's nod on the beat. Zero never nods.")]
        public float Nod = 9f;

        public void AssignAnchors(Transform leftFoot, Transform rightFoot, Transform leftHand, Transform rightHand)
        {
            LeftFoot = leftFoot;
            RightFoot = rightFoot;
            LeftHand = leftHand;
            RightHand = rightHand;
        }
    }
}
