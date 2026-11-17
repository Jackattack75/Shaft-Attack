using System.Collections.Generic;
using UnityEngine;

namespace ShaftAttack
{
    /// <summary>
    /// Closes Digby's fingers round whatever his hand is holding (v7, 11-16), so any gun model is held right without
    /// hand-made poses: each finger starts open and closes like a real hand on a bar - all its joints together until a
    /// segment touches the gun, then only the joints past that segment, until every segment rests on it. The index finger
    /// of a trigger hand instead goes to the gun's Trigger marker. Works on the gun's own triangles near the hand (meshes
    /// must be Read/Write; otherwise the renderer bounds are used). Run once per gun and hand; the hand never moves on
    /// the gun, so the result is kept.
    /// </summary>
    public static class GripSolver
    {
        /// <summary>Half the thickness of a finger in his own units (the game scales the whole body).</summary>
        public const float FingerRadius = 0.021f;
        const float Step = 2f;

        /// <summary>The gun's triangles (world space, three points each) with a corner within radius of centre.</summary>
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
                if (!m.isReadable)
                {
                    AddBox(tris, M, m.bounds);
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
                    tris.Add(b);
                    tris.Add(c);
                }
            }
            return tris;
        }

        private static void AddBox(List<Vector3> tris, Matrix4x4 M, Bounds b)
        {
            Vector3 mn = b.min, mx = b.max;
            Vector3[] c = new Vector3[8];
            for (int i = 0; i < 8; i++)
                c[i] = M.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? mn.x : mx.x, (i & 2) == 0 ? mn.y : mx.y, (i & 4) == 0 ? mn.z : mx.z));
            int[] f = { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 };
            for (int i = 0; i < f.Length; i++) tris.Add(c[f[i]]);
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

        /// <summary>Distance from segment a-b (5 samples) to the triangles, minus r: below 0 = the finger touches.</summary>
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

        /// <summary>Does the finger segment a-b (radius r, 5 samples) touch any of the triangles?</summary>
        private static bool Touches(Vector3 a, Vector3 b, float r, List<Vector3> tris, Vector3[] cen, float[] rad)
        {
            Vector3 mid = (a + b) * 0.5f;
            float half = (b - a).magnitude * 0.5f + r;
            float r2 = r * r;
            for (int t = 0; t < cen.Length; t++)
            {
                float lim = half + rad[t];
                if ((cen[t] - mid).sqrMagnitude > lim * lim) continue;
                Vector3 A = tris[3 * t], B = tris[3 * t + 1], C = tris[3 * t + 2];
                for (int s = 0; s <= 4; s++)
                {
                    Vector3 q = Vector3.Lerp(a, b, s * 0.25f);
                    if ((ClosestOnTriangle(q, A, B, C) - q).sqrMagnitude < r2) return true;
                }
            }
            return false;
        }

        private static bool AnyTouch(ArmChain arm, int d, float r, List<Vector3> tris, Vector3[] cen, float[] rad)
        {
            for (int k = 0; k < 3; k++)
                if (Touches(arm.Joint(d, k), arm.Joint(d, k + 1), r * (1f - 0.08f * k), tris, cen, rad)) return true;
            return false;
        }

        /// <summary>
        /// Close the chosen fingers (digits[d] true) round the triangles, starting from `start`. The arm must already
        /// hold the gun (hand placed). Returns the pose; the fingers are left in it.
        /// </summary>
        public static HandPose Wrap(ArmChain arm, List<Vector3> tris, HandPose start, bool[] digits)
        {
            HandPose p = start.Clone();
            float r = FingerRadius * arm.hand.lossyScale.x;
            // a bounding sphere per triangle, so most of them are skipped with one distance check
            int n = tris.Count / 3;
            Vector3[] cen = new Vector3[n];
            float[] rad = new float[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 a = tris[3 * i], b = tris[3 * i + 1], c = tris[3 * i + 2];
                cen[i] = (a + b + c) / 3f;
                rad[i] = Mathf.Sqrt(Mathf.Max((a - cen[i]).sqrMagnitude, Mathf.Max((b - cen[i]).sqrMagnitude, (c - cen[i]).sqrMagnitude)));
            }
            for (int d = 0; d < 5; d++)
            {
                if (!arm.HasDigit(d)) continue;
                arm.SetDigit(d, p.curl[d], p.thumbIn);
                if (!digits[d] || tris.Count == 0) continue;
                Vector3 ratio = d == HandPose.Thumb ? new Vector3(0.35f, 1f, 1f) : new Vector3(1f, 1.15f, 0.85f);
                Vector3 max = d == HandPose.Thumb ? new Vector3(35f, 75f, 85f) : new Vector3(95f, 110f, 90f);
                bool[] act = { true, true, true };
                Vector3 c = p.curl[d];
                float tin = p.thumbIn;
                // start clear of the gun: open the finger further while it still touches (a thick grip)
                for (int tries = 0; tries < 6 && AnyTouch(arm, d, r, tris, cen, rad); tries++)
                {
                    c -= new Vector3(8f, 6f, 4f);
                    arm.SetDigit(d, c, tin);
                }
                // a segment still in the gun at the start can't tell us anything: skip it
                bool[] skip = new bool[3];
                for (int k = 0; k < 3; k++)
                    skip[k] = Touches(arm.Joint(d, k), arm.Joint(d, k + 1), r * (1f - 0.08f * k), tris, cen, rad);
                for (int it = 0; it < 90; it++)
                {
                    Vector3 before = c;
                    float tinBefore = tin;
                    bool any = false;
                    for (int j = 0; j < 3; j++)
                    {
                        if (!act[j]) continue;
                        c[j] = Mathf.Min(c[j] + Step * ratio[j], max[j]);
                        if (c[j] >= max[j]) act[j] = false;
                        any = true;
                    }
                    if (!any) break;
                    if (d == HandPose.Thumb && act[0]) tin = Mathf.Min(tin + 0.8f, 35f);   // the base turns in until it touches
                    arm.SetDigit(d, c, tin);
                    for (int k = 2; k >= 0; k--)
                    {
                        if (skip[k]) continue;
                        float rk = r * (1f - 0.08f * k);
                        if (Touches(arm.Joint(d, k), arm.Joint(d, k + 1), rk, tris, cen, rad))
                        {
                            for (int j = 0; j <= k; j++)
                            {
                                if (act[j]) c[j] = before[j];
                                act[j] = false;
                            }
                            if (d == HandPose.Thumb && k == 0) tin = tinBefore;
                            arm.SetDigit(d, c, tin);
                            break;
                        }
                    }
                    if (!act[0] && !act[1] && !act[2]) break;
                }
                p.curl[d] = c;
                if (d == HandPose.Thumb) p.thumbIn = tin;
            }
            return p;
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
