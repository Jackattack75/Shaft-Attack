using System.Collections.Generic;
using UnityEngine;

namespace ShaftAttack
{
    /// <summary>
    /// Puts Digby's fingers round whatever his hand is holding (v7, 11-16/17), so any gun model is held right without
    /// hand-made poses (GripFor): the hand is slid along the gun until his gloves' grip shape sits round the handle,
    /// each finger is eased onto it, and the index finger of a trigger hand goes to the gun's Trigger marker. Works on
    /// the gun's own triangles near the hand, with inside / outside from the triangles' facing (the gun meshes must be
    /// Read/Write: Weapons import settings; otherwise the renderer bounds are used). Run once per gun and hand; the
    /// hand never moves on the gun, so the result is kept.
    /// </summary>
    public static class GripSolver
    {
        /// <summary>Half the thickness of a finger in his own units (the game scales the whole body).</summary>
        public const float FingerRadius = 0.021f;
        const float Step = 2f;

        /// <summary>The gun's triangles (world space, three points each, wound so they face out of the gun) with a
        /// corner or their closest point within radius of centre.</summary>
        public static List<Vector3> TrianglesNear(GunModel gun, Vector3 centre, float radius)
        {
            List<Vector3> tris = new List<Vector3>();
            float r2 = radius * radius;
            foreach (MeshFilter mf in gun.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.name.Contains("Flash")) continue;
                Mesh m = mf.sharedMesh;
                if (m == null) continue;
                Matrix4x4 M = mf.transform.localToWorldMatrix;
                bool flip = M.determinant < 0f;                     // a mirrored transform turns the winding inside out
                if (!m.isReadable)
                {
                    AddBox(tris, M, m.bounds, flip);
                    continue;
                }
                Vector3[] v = m.vertices;
                int[] t = m.triangles;
                Vector3[] w = new Vector3[v.Length];
                for (int i = 0; i < v.Length; i++) w[i] = M.MultiplyPoint3x4(v[i]);
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 a = w[t[i]], b = w[t[i + 1]], c = w[t[i + 2]];
                    if ((a - centre).sqrMagnitude > r2 && (b - centre).sqrMagnitude > r2 && (c - centre).sqrMagnitude > r2)
                    {
                        Vector3 q = ClosestOnTriangle(centre, a, b, c);
                        if ((q - centre).sqrMagnitude > r2) continue;
                    }
                    tris.Add(a);
                    tris.Add(flip ? c : b);
                    tris.Add(flip ? b : c);
                }
            }
            return tris;
        }

        private static void AddBox(List<Vector3> tris, Matrix4x4 M, Bounds b, bool flip)
        {
            Vector3 mn = b.min, mx = b.max;
            Vector3[] c = new Vector3[8];
            for (int i = 0; i < 8; i++)
                c[i] = M.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? mn.x : mx.x, (i & 2) == 0 ? mn.y : mx.y, (i & 4) == 0 ? mn.z : mx.z));
            // wound to face out of the box
            int[] f = { 0, 3, 1, 0, 2, 3, 4, 7, 6, 4, 5, 7, 0, 5, 4, 0, 1, 5, 2, 7, 3, 2, 6, 7, 0, 6, 2, 0, 4, 6, 1, 7, 5, 1, 3, 7 };
            for (int i = 0; i < f.Length; i += 3)
            {
                tris.Add(c[f[i]]);
                tris.Add(c[f[flip ? i + 2 : i + 1]]);
                tris.Add(c[f[flip ? i + 1 : i + 2]]);
            }
        }

        /// <summary>Closest point on triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5).</summary>
        public static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            float denom = 1f / (va + vb + vc);
            float v = vb * denom, w = vc * denom;
            return a + ab * v + ac * w;
        }

        /// <summary>The triangles with what's needed to ask "how far inside / outside": face normals and a bounding
        /// sphere each.</summary>
        public class Surface
        {
            public readonly Vector3[] a, b, c, n, cen;
            public readonly float[] rad;
            public int Count { get { return a.Length; } }

            public Surface(List<Vector3> tris)
            {
                int k = tris.Count / 3;
                a = new Vector3[k]; b = new Vector3[k]; c = new Vector3[k]; n = new Vector3[k]; cen = new Vector3[k];
                rad = new float[k];
                for (int i = 0; i < k; i++)
                {
                    a[i] = tris[3 * i]; b[i] = tris[3 * i + 1]; c[i] = tris[3 * i + 2];
                    n[i] = Vector3.Cross(b[i] - a[i], c[i] - a[i]).normalized;      // Unity winding: faces out
                    cen[i] = (a[i] + b[i] + c[i]) / 3f;
                    rad[i] = Mathf.Sqrt(Mathf.Max((a[i] - cen[i]).sqrMagnitude, Mathf.Max((b[i] - cen[i]).sqrMagnitude, (c[i] - cen[i]).sqrMagnitude)));
                }
            }

            /// <summary>Distance from p to the gun's surface: + outside, - inside (by the nearest face's facing).
            /// Anything further than `far` just returns far.</summary>
            public float Signed(Vector3 p, float far)
            {
                float best = far * far;
                int bi = -1;
                Vector3 bq = p;
                for (int i = 0; i < a.Length; i++)
                {
                    float lim = Mathf.Sqrt(best) + rad[i];
                    if ((cen[i] - p).sqrMagnitude > lim * lim) continue;
                    Vector3 q = ClosestOnTriangle(p, a[i], b[i], c[i]);
                    float d = (q - p).sqrMagnitude;
                    if (d < best - 1e-12f || (bi >= 0 && d <= best + 1e-12f && Mathf.Abs(Vector3.Dot((p - q).normalized, n[i])) > Mathf.Abs(Vector3.Dot((p - bq).normalized, n[bi]))))
                    {
                        best = d;
                        bi = i;
                        bq = q;
                    }
                }
                if (bi < 0) return far;
                float dist = Mathf.Sqrt(best);
                return Vector3.Dot(p - bq, n[bi]) >= 0f ? dist : -dist;
            }

            /// <summary>How deep a finger segment a-b of radius r presses into the gun (0 = clear).</summary>
            public float Press(Vector3 pa, Vector3 pb, float r)
            {
                float worst = 0f;
                for (int s = 0; s <= 4; s++)
                {
                    Vector3 p = Vector3.Lerp(pa, pb, s * 0.25f);
                    float d = r - Signed(p, r + 0.05f);
                    if (d > worst) worst = d;
                }
                return worst;
            }
        }

        /// <summary>Distance from segment a-b (5 samples) to the triangles, minus r (kept for the test probe).</summary>
        public static float Clearance(Vector3 a, Vector3 b, float r, List<Vector3> tris)
        {
            float best = float.MaxValue;
            for (int s = 0; s <= 4; s++)
            {
                Vector3 p = Vector3.Lerp(a, b, s * 0.25f);
                for (int i = 0; i + 2 < tris.Count; i += 3)
                {
                    float d = (ClosestOnTriangle(p, tris[i], tris[i + 1], tris[i + 2]) - p).sqrMagnitude;
                    if (d < best) best = d;
                }
            }
            return Mathf.Sqrt(best) - r;
        }

        /// <summary>
        /// The first time a hand holds a gun: where on the marker (Grip or Foregrip) the hand sits and how its fingers
        /// close round the handle. Digby's gloves were made round the pickaxe handle; a gun's grip is thicker and its
        /// trigger guard and magazine sit right where his fat fingers curl, so for a trigger hand the gun is slid along
        /// its own forward axis and up / down the handle until the Grip pose's fingers sit round the handle instead of
        /// in it, with the index finger still able to reach the trigger (gun.handShift, used from the next frame by
        /// HandPoint / PlaceByHand). Then each finger is eased open while it presses into the gun, or closed while it
        /// floats, and the index finger goes to the trigger. Call with the hand on the marker as placed now.
        /// </summary>
        public static HandPose GripFor(ArmChain arm, GunModel gun, Transform marker, bool trigger)
        {
            float sc = arm.hand.lossyScale.x;
            List<Vector3> tris = TrianglesNear(gun, marker.position, 0.24f * sc);
            Surface surf = new Surface(tris);
            HandPose p = HandPose.Grip();
            arm.SetHand(p, 1f);
            Vector3 o = Vector3.zero;
            if (trigger && surf.Count > 0)
            {
                Vector3 shift = FitHand(arm, gun, surf, sc);
                o = marker.rotation * (shift - gun.handShift);       // relative to where the hand is now
                gun.handShift = shift;
            }
            if (surf.Count > 0)
                for (int d = 0; d < 5; d++)
                    if (!(trigger && d == HandPose.Index)) Settle(arm, surf, p, d, o, sc);
            if (trigger) AimIndex(arm, p, TriggerPoint(gun) - o);
            arm.SetHand(p, 1f);
            return p;
        }

        /// <summary>Hand position on the grip (marker axes: x right, y up the handle, z forward; world metres) with the
        /// least of the Grip pose's fingers inside the gun, the index knuckle still within reach of the trigger.</summary>
        private static Vector3 FitHand(ArmChain arm, GunModel gun, Surface surf, float sc)
        {
            float r = FingerRadius * sc;
            List<Vector3> pa = new List<Vector3>(), pb = new List<Vector3>();
            List<float> pr = new List<float>();
            foreach (int d in new[] { HandPose.Thumb, HandPose.Middle, HandPose.Ring, HandPose.Pinky })
            {
                if (!arm.HasDigit(d)) continue;
                for (int k = 0; k < 3; k++)
                {
                    pa.Add(arm.Joint(d, k));
                    pb.Add(arm.Joint(d, k + 1));
                    pr.Add(r * (1f - 0.08f * k));
                }
            }
            Vector3 tp = TriggerPoint(gun);
            bool idx = arm.HasDigit(HandPose.Index);
            Vector3 j0 = idx ? arm.Joint(HandPose.Index, 0) : Vector3.zero;
            float reach = 0f;
            if (idx) for (int k = 0; k < 3; k++) reach += Vector3.Distance(arm.Joint(HandPose.Index, k), arm.Joint(HandPose.Index, k + 1));
            Quaternion g = gun.grip.rotation;
            float best = float.MaxValue;
            Vector3 bestShift = Vector3.zero;
            for (int iz = -10; iz <= 3; iz++)
                for (int iy = -2; iy <= 2; iy++)
                {
                    Vector3 shift = new Vector3(0f, iy * 0.015f, iz * 0.01f) * sc;
                    Vector3 o = g * shift;
                    float pen = 0f;
                    for (int i = 0; i < pa.Count; i++) pen += surf.Press(pa[i] + o, pb[i] + o, pr[i]);
                    float miss = idx ? Mathf.Max(0f, Vector3.Distance(j0 + o, tp) - 0.8f * reach) : 0f;
                    float cost = pen + 3f * miss + 0.1f * shift.magnitude;
                    if (cost < best)
                    {
                        best = cost;
                        bestShift = shift;
                    }
                }
            return bestShift;
        }

        /// <summary>One finger from the pose: opened a little at a time while it presses into the gun (it gets better),
        /// or closed while it doesn't touch it. o = how far the hand will move (test points are moved by it).</summary>
        private static void Settle(ArmChain arm, Surface surf, HandPose p, int d, Vector3 o, float sc)
        {
            if (!arm.HasDigit(d)) return;
            float r = FingerRadius * sc, tol = 0.004f * sc;
            Vector3 c = p.curl[d];
            Vector3 step = d == HandPose.Thumb ? new Vector3(1f, 3f, 3f) : new Vector3(3f, 3f, 2f);
            arm.SetDigit(d, c, p.thumbIn);
            float pen = DigitPress(arm, surf, d, o, r);
            if (pen > tol)
            {
                for (int i = 0; i < 9; i++)
                {
                    Vector3 c2 = c - step;
                    arm.SetDigit(d, c2, p.thumbIn);
                    float pen2 = DigitPress(arm, surf, d, o, r);
                    if (pen2 >= pen - 0.0005f * sc) break;           // opening doesn't help any more
                    c = c2;
                    pen = pen2;
                    if (pen <= tol) break;
                }
            }
            else
            {
                for (int i = 0; i < 8; i++)
                {
                    if (DigitGap(arm, surf, d, o, r) < 0.006f * sc) break;   // resting on it
                    Vector3 c2 = c + step;
                    arm.SetDigit(d, c2, p.thumbIn);
                    if (DigitPress(arm, surf, d, o, r) > tol) break;
                    c = c2;
                }
            }
            p.curl[d] = c;
            arm.SetDigit(d, c, p.thumbIn);
        }

        private static float DigitPress(ArmChain arm, Surface surf, int d, Vector3 o, float r)
        {
            float worst = 0f;
            for (int k = 0; k < 3; k++)
                worst = Mathf.Max(worst, surf.Press(arm.Joint(d, k) + o, arm.Joint(d, k + 1) + o, r * (1f - 0.08f * k)));
            return worst;
        }

        /// <summary>Smallest gap between the finger's last two segments and the gun (how far it floats).</summary>
        private static float DigitGap(ArmChain arm, Surface surf, int d, Vector3 o, float r)
        {
            float gap = float.MaxValue;
            for (int k = 1; k < 3; k++)
                for (int s = 0; s <= 4; s++)
                {
                    Vector3 q = Vector3.Lerp(arm.Joint(d, k), arm.Joint(d, k + 1), s * 0.25f) + o;
                    gap = Mathf.Min(gap, surf.Signed(q, r + 0.05f) - r * (1f - 0.08f * k));
                }
            return gap;
        }

        /// <summary>Bend the index finger so its pad comes as close as it can to `target` (the trigger).</summary>
        public static void AimIndex(ArmChain arm, HandPose p, Vector3 target)
        {
            if (!arm.HasDigit(HandPose.Index)) return;
            Vector3 start = new Vector3(-30f, -20f, -10f), path = new Vector3(100f, 100f, 75f);
            float best = float.MaxValue;
            Vector3 bestC = p.curl[HandPose.Index];
            for (int i = 0; i <= 50; i++)
            {
                Vector3 c = start + path * (i / 50f);
                arm.SetDigit(HandPose.Index, c, 0f);
                Vector3 pad = Vector3.Lerp(arm.Joint(HandPose.Index, 2), arm.Joint(HandPose.Index, 3), 0.55f);
                float dd = (pad - target).sqrMagnitude;
                if (dd < best)
                {
                    best = dd;
                    bestC = c;
                }
            }
            p.curl[HandPose.Index] = bestC;
            arm.SetDigit(HandPose.Index, bestC, 0f);
        }

        /// <summary>A gun's trigger point for the finger pad: a little way down the trigger blade from its pivot.</summary>
        public static Vector3 TriggerPoint(GunModel gun)
        {
            if (gun.trigger == null) return gun.grip.position + gun.grip.forward * 0.05f + gun.grip.up * 0.02f;
            Vector3 down = -gun.grip.up;
            return gun.trigger.position + down * 0.012f * gun.transform.lossyScale.x + gun.grip.forward * 0.004f * gun.transform.lossyScale.x;
        }
    }
}
