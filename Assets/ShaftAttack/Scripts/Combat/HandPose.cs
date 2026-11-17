using UnityEngine;

namespace ShaftAttack
{
    /// <summary>
    /// A hand shape for Digby's five-finger gloves (v7, 11-16): how far each joint curls, in degrees from the glove as
    /// modelled (+ = toward the palm), for the thumb, index, middle, ring and little finger (knuckle, middle joint, end
    /// joint), plus how far the thumb turns in toward the fingers. ArmChain.SetHand puts it on the bones.
    /// The same names and numbers as the hand poses keyed in Blender (tools/rig/hands7.py, there with the opposite sign).
    /// </summary>
    [System.Serializable]
    public class HandPose
    {
        public const int Thumb = 0, Index = 1, Middle = 2, Ring = 3, Pinky = 4;

        [Tooltip("Per finger: knuckle, middle joint, end joint (degrees, + = curl toward the palm).")]
        public Vector3[] curl = new Vector3[5];
        [Tooltip("Thumb turned in toward the fingers (degrees).")]
        public float thumbIn;

        public HandPose() { }

        public HandPose(Vector3 thumb, Vector3 index, Vector3 middle, Vector3 ring, Vector3 pinky, float thumbIn)
        {
            curl = new[] { thumb, index, middle, ring, pinky };
            this.thumbIn = thumbIn;
        }

        public HandPose Clone()
        {
            return new HandPose(curl[0], curl[1], curl[2], curl[3], curl[4], thumbIn);
        }

        public static HandPose Lerp(HandPose a, HandPose b, float t)
        {
            HandPose p = new HandPose();
            for (int i = 0; i < 5; i++) p.curl[i] = Vector3.LerpUnclamped(a.curl[i], b.curl[i], t);
            p.thumbIn = Mathf.LerpUnclamped(a.thumbIn, b.thumbIn, t);
            return p;
        }

        /// <summary>A loose, natural hand (the idle pose).</summary>
        public static HandPose Relaxed()
        {
            return new HandPose(new Vector3(0, 6, 8), new Vector3(6, 10, 8), new Vector3(10, 14, 10), new Vector3(14, 18, 12),
                                new Vector3(18, 22, 14), 0f);
        }

        /// <summary>Round a handle against the palm (the pickaxe grip). The start for wrapping a gun's grip.</summary>
        public static HandPose Grip()
        {
            return new HandPose(new Vector3(6, 30, 40), new Vector3(14, 24, 36), new Vector3(14, 26, 38), new Vector3(16, 28, 40),
                                new Vector3(18, 30, 42), 20f);
        }

        /// <summary>Fingers bent back and spread, thumb out: clear of anything in the hand, the start the grip solver
        /// closes from.</summary>
        public static HandPose WideOpen()
        {
            return new HandPose(new Vector3(-20, -20, -10), new Vector3(-35, -25, -15), new Vector3(-35, -25, -15),
                                new Vector3(-35, -25, -15), new Vector3(-35, -25, -15), -15f);
        }

        /// <summary>Fingers nearly straight, thumb out.</summary>
        public static HandPose Open()
        {
            return new HandPose(new Vector3(-4, -4, -2), new Vector3(-6, -6, -4), new Vector3(-6, -6, -4), new Vector3(-6, -6, -4),
                                new Vector3(-6, -6, -4), -4f);
        }
    }
}
