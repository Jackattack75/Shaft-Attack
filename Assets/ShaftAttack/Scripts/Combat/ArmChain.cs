using System.Collections.Generic;
using UnityEngine;

namespace ShaftAttack
{
    /// <summary>
    /// One of Digby's arms, posed from code: two-bone IK (upper arm, forearm) that puts his hand where a gun needs it,
    /// plus the half-joint helper bones (they normally follow by a Blender constraint, which Unity doesn't have) and the
    /// fingers. Used for the first-person arms (GunViewmodel) and for holding guns in third person (DigbyGunHold).
    /// v7 (11-16): five fingers, three bones each (<Side>Thumb1..3, Index1..3, Middle1..3, Ring1..3, Pinky1..3); a
    /// HandPose (degrees per joint, + = toward the palm) goes on them with SetHand, GripSolver closes them round a gun.
    /// Call CaptureRest once while the skeleton is still in its rest pose (Awake / Start, before the Animator runs).
    /// </summary>
    public class ArmChain
    {
        public static readonly string[] Digits = { "Thumb", "Index", "Middle", "Ring", "Pinky" };

        /// <summary>The 15 finger bone names of one hand ("Right" / "Left").</summary>
        public static string[] FingerBones(string side)
        {
            List<string> l = new List<string>();
            foreach (string d in Digits)
                for (int k = 1; k <= 3; k++) l.Add(side + d + k);
            return l.ToArray();
        }

        /// <summary>Every bone that moves one arm's skin: the arm, its helper and the fingers.</summary>
        public static string[] ArmBones(string side)
        {
            string k = side.Substring(0, 1);
            List<string> l = new List<string> { side + "UpperArm", side + "LowerArm", side + "Hand", "Half_Elbow." + k };
            l.AddRange(FingerBones(side));
            return l.ToArray();
        }

        public Transform upper, lower, hand, halfElbow, halfShoulder, grip;
        /// <summary>Share of the hand's turn about the forearm that Solve gives to the forearm itself (11-17). A real
        /// forearm turns along its length; with all of the turn at the wrist the glove's cuff wrung like a towel.</summary>
        public float twistShare = 0.5f;
        public readonly Transform[,] finger = new Transform[5, 3];
        /// <summary>v6 names kept for old code: the index finger's first two bones.</summary>
        public Transform index1 { get { return finger[1, 0]; } }
        public Transform index2 { get { return finger[1, 1]; } }

        private Quaternion upperRest, lowerRest, handRest, halfElbowRest, halfShoulderRest;
        private readonly Quaternion[,] fingerRest = new Quaternion[5, 3];
        private readonly Vector3[,] curlAxis = new Vector3[5, 3];     // local axis: + angle = curl toward the palm
        private Vector3 thumbInAxis = Vector3.forward;                  // Thumb1 local axis: + = toward the fingers
        private readonly float[] tipLength = new float[5];              // end joint -> fingertip (local, unscaled)
        private bool ready;

        /// <summary>side = "Right" or "Left"; gripName = the bone in that fist ("Pickaxe" right, "LeftGrip" left).</summary>
        public static ArmChain Find(Transform root, string side, string gripName)
        {
            ArmChain a = new ArmChain();
            string k = side.Substring(0, 1);
            a.upper = Deep(root, side + "UpperArm");
            a.lower = Deep(root, side + "LowerArm");
            a.hand = Deep(root, side + "Hand");
            for (int d = 0; d < 5; d++)
                for (int j = 0; j < 3; j++)
                    a.finger[d, j] = Deep(root, side + Digits[d] + (j + 1));
            a.halfElbow = Deep(root, "Half_Elbow." + k);
            a.halfShoulder = Deep(root, "Half_Shoulder." + k);
            a.grip = gripName != null ? Deep(root, gripName) : null;
            return a.upper != null && a.lower != null && a.hand != null ? a : null;
        }

        public bool HasDigit(int d) { return finger[d, 0] != null && finger[d, 1] != null && finger[d, 2] != null; }
        public bool HasFinger { get { return HasDigit(HandPose.Index); } }
        public bool HasHand { get { return HasDigit(0) && HasDigit(1) && HasDigit(2) && HasDigit(3) && HasDigit(4); } }
        public float Reach { get { return Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, hand.position); } }

        public void CaptureRest()
        {
            upperRest = upper.localRotation;
            lowerRest = lower.localRotation;
            handRest = hand.localRotation;
            if (halfElbow != null) halfElbowRest = halfElbow.localRotation;
            if (halfShoulder != null) halfShoulderRest = halfShoulder.localRotation;
            // which way is "curl"? The way that brings the fingertip toward the palm (the grip point is in the palm)
            Vector3 palm = grip != null ? grip.position : hand.position;
            for (int d = 0; d < 5; d++)
            {
                if (!HasDigit(d)) continue;
                for (int j = 0; j < 3; j++) fingerRest[d, j] = finger[d, j].localRotation;
                tipLength[d] = 0.8f * finger[d, 2].localPosition.magnitude;
                for (int j = 0; j < 3; j++) curlAxis[d, j] = CurlAxis(d, j, palm);
            }
            if (HasDigit(HandPose.Thumb) && HasDigit(HandPose.Index))
            {
                // thumb "in": the turn of Thumb1 about its local Z that brings the thumb tip toward the index knuckle
                Transform t1 = finger[0, 0];
                Vector3 target = finger[1, 0].position;
                Quaternion keep = t1.localRotation;
                t1.localRotation = keep * Quaternion.AngleAxis(20f, Vector3.forward);
                float plus = Vector3.Distance(Joint(0, 3), target);
                t1.localRotation = keep * Quaternion.AngleAxis(-20f, Vector3.forward);
                float minus = Vector3.Distance(Joint(0, 3), target);
                t1.localRotation = keep;
                thumbInAxis = plus < minus ? Vector3.forward : Vector3.back;
            }
            ready = true;
        }

        private Vector3 CurlAxis(int d, int j, Vector3 palm)
        {
            Transform b = finger[d, j];
            Quaternion keep = b.localRotation;
            b.localRotation = keep * Quaternion.AngleAxis(20f, Vector3.right);
            float plus = Vector3.Distance(Joint(d, 3), palm);
            b.localRotation = keep * Quaternion.AngleAxis(-20f, Vector3.right);
            float minus = Vector3.Distance(Joint(d, 3), palm);
            b.localRotation = keep;
            return plus < minus ? Vector3.right : Vector3.left;
        }

        /// <summary>Joint k of finger d in the world: 0 knuckle, 1 middle joint, 2 end joint, 3 fingertip.</summary>
        public Vector3 Joint(int d, int k)
        {
            if (k < 3) return finger[d, k].position;
            Transform e = finger[d, 2], m = finger[d, 1];
            Vector3 dir = (e.position - m.position).normalized;
            return e.position + dir * tipLength[d] * e.lossyScale.x;
        }

        /// <summary>Put the arm back in its rest pose (no Animator on it).</summary>
        public void ResetPose()
        {
            if (!ready) return;
            upper.localRotation = upperRest;
            lower.localRotation = lowerRest;
            hand.localRotation = handRest;
            for (int d = 0; d < 5; d++)
                if (HasDigit(d))
                    for (int j = 0; j < 3; j++) finger[d, j].localRotation = fingerRest[d, j];
            UpdateHelpers();
        }

        /// <summary>One finger: curl per joint (degrees from the modelled glove, + toward the palm); thumbIn only for
        /// the thumb.</summary>
        public void SetDigit(int d, Vector3 curl, float thumbIn)
        {
            if (!ready || !HasDigit(d)) return;
            for (int j = 0; j < 3; j++)
            {
                Quaternion q = fingerRest[d, j];
                if (d == HandPose.Thumb && j == 0) q = q * Quaternion.AngleAxis(thumbIn, thumbInAxis);
                finger[d, j].localRotation = q * Quaternion.AngleAxis(curl[j], curlAxis[d, j]);
            }
        }

        /// <summary>The whole hand; weight blends from whatever the fingers are doing now (e.g. the Animator's pose).</summary>
        public void SetHand(HandPose p, float weight)
        {
            if (!ready || p == null || weight <= 0f) return;
            for (int d = 0; d < 5; d++)
            {
                if (!HasDigit(d)) continue;
                for (int j = 0; j < 3; j++)
                {
                    Quaternion q = fingerRest[d, j];
                    if (d == HandPose.Thumb && j == 0) q = q * Quaternion.AngleAxis(p.thumbIn, thumbInAxis);
                    q = q * Quaternion.AngleAxis(p.curl[d][j], curlAxis[d, j]);
                    finger[d, j].localRotation = weight >= 1f ? q : Quaternion.Slerp(finger[d, j].localRotation, q, weight);
                }
            }
        }

        /// <summary>Where the hand bone has to be so its grip bone ends up at (gripPos, gripRot).</summary>
        public void HandForGrip(Vector3 gripPos, Quaternion gripRot, out Vector3 handPos, out Quaternion handRot)
        {
            if (grip == null)
            {
                handPos = gripPos;
                handRot = gripRot;
                return;
            }
            handRot = gripRot * Quaternion.Inverse(grip.localRotation);
            handPos = gripPos - handRot * Vector3.Scale(grip.localPosition, hand.lossyScale);
        }

        /// <summary>
        /// Two-bone IK: wrist to handPos (as close as the arm reaches), hand turned to handRot, the elbow bending toward
        /// `pole` (a direction). weight 0..1 blends from whatever pose the arm has now (e.g. the Animator's) to the IK.
        /// </summary>
        public void Solve(Vector3 handPos, Quaternion handRot, Vector3 pole, float weight)
        {
            if (weight <= 0f) return;
            Quaternion u0 = upper.localRotation, l0 = lower.localRotation, h0 = hand.localRotation;

            Vector3 a = upper.position;
            float lab = Vector3.Distance(a, lower.position);
            float lbc = Vector3.Distance(lower.position, hand.position);
            Vector3 at = handPos - a;
            float lat = Mathf.Clamp(at.magnitude, 0.001f, (lab + lbc) * 0.999f);
            Vector3 dir = at.sqrMagnitude > 1e-8f ? at.normalized : upper.up;
            Vector3 bend = Vector3.ProjectOnPlane(pole, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(Vector3.down, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(Vector3.forward, dir);
            bend.Normalize();
            float cosA = Mathf.Clamp((lab * lab + lat * lat - lbc * lbc) / (2f * lab * lat), -1f, 1f);
            float sinA = Mathf.Sqrt(1f - cosA * cosA);
            Vector3 elbow = a + (dir * cosA + bend * sinA) * lab;
            Vector3 wrist = a + dir * lat;

            // upper arm: aim at the elbow, then roll it about its own length so the forearm bends toward the wrist
            // (an explicit roll: FromToRotation picks any axis when the bend has to flip right round, which threw
            // the arm up in the air)
            upper.rotation = FromTo(lower.position - a, elbow - a, bend) * upper.rotation;
            Vector3 axis = (elbow - a).normalized;
            Vector3 nowBend = Vector3.ProjectOnPlane(hand.position - a, axis);
            Vector3 wantBend = Vector3.ProjectOnPlane(wrist - a, axis);
            if (nowBend.sqrMagnitude > 1e-8f && wantBend.sqrMagnitude > 1e-8f)
                upper.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(nowBend, wantBend, axis), axis) * upper.rotation;
            // forearm: aim at the wrist
            lower.rotation = FromTo(hand.position - lower.position, wrist - lower.position, bend) * lower.rotation;
            hand.rotation = handRot;
            if (twistShare > 0f)
            {
                // how far the hand has turned about the forearm since the rest pose; the forearm takes its share of it
                // (turning about its own length moves neither the elbow nor the wrist), the hand keeps where it is
                Vector3 axisL = hand.localPosition.normalized;
                float tw = TwistAbout(hand.localRotation * Quaternion.Inverse(handRest), axisL);
                lower.localRotation = lower.localRotation * Quaternion.AngleAxis(tw * twistShare, axisL);
                hand.rotation = handRot;
            }

            if (weight < 1f)
            {
                upper.localRotation = Quaternion.Slerp(u0, upper.localRotation, weight);
                lower.localRotation = Quaternion.Slerp(l0, lower.localRotation, weight);
                hand.localRotation = Quaternion.Slerp(h0, hand.localRotation, weight);
            }
            UpdateHelpers();
        }

        /// <summary>Signed angle (degrees) of q's turn about axis (swing-twist split).</summary>
        private static float TwistAbout(Quaternion q, Vector3 axis)
        {
            float p = q.x * axis.x + q.y * axis.y + q.z * axis.z;
            float a = 2f * Mathf.Atan2(p, q.w) * Mathf.Rad2Deg;
            if (a > 180f) a -= 360f;
            if (a < -180f) a += 360f;
            return a;
        }

        /// <summary>FromToRotation that turns about a sensible axis even when the two directions are opposite.</summary>
        private static Quaternion FromTo(Vector3 from, Vector3 to, Vector3 hint)
        {
            if (Vector3.Angle(from, to) < 179f) return Quaternion.FromToRotation(from, to);
            Vector3 axis = Vector3.Cross(from, hint);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(from, Vector3.up);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(from, Vector3.right);
            return Quaternion.AngleAxis(180f, axis.normalized);
        }

        /// <summary>The half-joint helpers turn half as far as the joint they sit on (as the Blender rig does).</summary>
        public void UpdateHelpers()
        {
            if (!ready) return;
            if (halfElbow != null)
                halfElbow.localRotation = halfElbowRest * Quaternion.Slerp(Quaternion.identity, Quaternion.Inverse(lowerRest) * lower.localRotation, 0.5f);
            if (halfShoulder != null)
                halfShoulder.localRotation = halfShoulderRest * Quaternion.Slerp(Quaternion.identity, Quaternion.Inverse(upperRest) * upper.localRotation, 0.5f);
        }

        /// <summary>v6 trigger finger (kept for old code): knuckle and middle joint in degrees from the modelled shape
        /// (+ straighter, - curled).</summary>
        public void SetFinger(float knuckle, float middle, float weight)
        {
            if (!ready || !HasFinger || weight <= 0f) return;
            Quaternion a = fingerRest[1, 0] * Quaternion.AngleAxis(-knuckle, curlAxis[1, 0]);
            Quaternion b = fingerRest[1, 1] * Quaternion.AngleAxis(-middle, curlAxis[1, 1]);
            index1.localRotation = weight >= 1f ? a : Quaternion.Slerp(index1.localRotation, a, weight);
            index2.localRotation = weight >= 1f ? b : Quaternion.Slerp(index2.localRotation, b, weight);
        }

        public static Transform Deep(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                Transform f = Deep(t.GetChild(i), name);
                if (f != null) return f;
            }
            return null;
        }
    }
}
