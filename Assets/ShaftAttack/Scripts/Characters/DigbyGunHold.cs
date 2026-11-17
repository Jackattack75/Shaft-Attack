using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaftAttack
{
    /// <summary>
    /// Digby's body holding his guns (what other players see; you see it in the third-person test view and in your
    /// shadow). Each frame, after the animation:
    ///   one-handed gun   right arm stretched out toward where you aim
    ///   two-handed gun   (11-16, Jack: "Low at the hip") held low at his right hip, beside his belly. His belly
    ///                    sticks out about half a metre in front of his hips and his arms are short, so his left hand
    ///                    can't get round it to the front grip (measured in Play mode): by default the left arm keeps
    ///                    its own animation (Left Hand On Gun turns the reach back on, for a shorter gun)
    /// (two-bone IK on top of the running / jumping animation, so the legs keep doing their thing). The fingers close
    /// round the gun's grip (GripSolver) and the trigger finger squeezes the trigger with each shot; the gun kicks back.
    /// The gun follows his body with a little lag and bob, so it moves with him instead of hanging stiff in the air.
    /// Guns he isn't holding hang on him: a one-handed gun at his right hip, a two-handed one across his back. Switching,
    /// his hand puts the old gun back there and fetches the new one.
    /// During a bomb throw the left hand lets go. In first person the arms holding a gun are folded out of your view
    /// (the gun view has its own arms) and the gun in his hand only casts a shadow.
    /// Sits on DigbyBody next to DigbyAnimDriver (Shaft Attack > Rebuild Weapons adds it).
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(50)]              // after DigbyAnimDriver's lean, before FirstPersonBody moves the body
    public class DigbyGunHold : MonoBehaviour
    {
        [Header("One-handed (metres from his right shoulder)")]
        [Tooltip("How far out in front the gun is held.")]
        public float oneHandOut = 0.5f;
        [Tooltip("Down / toward the middle of his body (- = out to his right: the upper arm then clears his chest).")]
        public float oneHandDown = 0.16f;
        public float oneHandIn = -0.16f;

        [Header("Two-handed, low at the hip (metres from his hips, his own right / forward / up)")]
        [Tooltip("Where his right hand holds the grip: to his right (out beside his belly)...")]
        public float hipRight = 0.44f;
        [Tooltip("...in front of him...")]
        public float hipForward = 0.3f;
        [Tooltip("...and above his hips (about belt height).")]
        public float hipUp = 0.15f;
        [Tooltip("The barrel points this much across him, to his left (degrees).")]
        public float hipYawIn = 4f;
        [Tooltip("Left hand on the front grip. Off by default: it can't reach round his belly without going through it.")]
        public bool leftHandOnGun = false;
        [Tooltip("Share of your look up / down the barrel follows (it's a hip hold, not aimed down the sights).")]
        public float hipPitchFollow = 0.45f;
        [Tooltip("Most the barrel tips up or down (degrees).")]
        public float hipPitchMax = 25f;
        [Tooltip("If his left hand can't reach the Foregrip it slides back along the gun, at most this far (metres).")]
        public float leftSlideBack = 0.16f;

        [Header("Feel")]
        [Tooltip("How quickly the gun follows his body (per second). Lower = heavier, more swing.")]
        public float follow = 16f;
        [Tooltip("How quickly the gun turns to where you aim (per second).")]
        public float turnFollow = 18f;
        [Tooltip("The gun rises with upward speed and sinks falling (metres per m/s, at most 6 cm).")]
        public float airLift = 0.006f;
        [Tooltip("Starting, stopping, jumping and landing push the gun the other way: metres per second of push per " +
                 "m/s of change in his speed. The spring brings it back.")]
        public float swing = 0.025f;

        [Header("Holsters (his own right / up / forward)")]
        [Tooltip("One-handed guns hang at his right hip: where the grip sits, from his hips (metres).")]
        public Vector3 hipHolster = new Vector3(0.31f, -0.02f, 0.02f);
        [Tooltip("Which way a holstered one-handed gun's muzzle points (his right / up / forward): down.")]
        public Vector3 hipMuzzle = new Vector3(0f, -1f, -0.18f);
        [Tooltip("Which way its top points: forward, so the grip sticks out backward for his hand.")]
        public Vector3 hipTop = new Vector3(0f, 0.18f, 1f);
        [Tooltip("Two-handed guns hang across his back: where the grip sits, from his chest (behind him, low on his " +
                 "right, where his short arm can reach).")]
        public Vector3 backHolster = new Vector3(0.22f, -0.12f, -0.3f);
        [Tooltip("Muzzle up over his left shoulder (crossing the pickaxe).")]
        public Vector3 backMuzzle = new Vector3(-0.6f, 1f, 0f);
        [Tooltip("Its top, lying flat on his back.")]
        public Vector3 backTop = new Vector3(-0.86f, -0.51f, 0f);
        [Tooltip("Share of a draw spent reaching for the holster before the gun comes up.")]
        public float grabAt = 0.45f;
        [Tooltip("Share of a gun-to-gun switch spent putting the old gun away.")]
        public float putAwayShare = 0.35f;

        private Loadout loadout;
        private PlayerGun shooter;
        private DigbyAnimDriver driver;
        private DigbyPickaxe pickaxe;
        private FirstPersonBody body;
        private Transform frame;
        private Transform hips, chest;
        private Transform gripBone;
        private Transform hipStow, backStow;
        private ArmChain right, left;
        private readonly Dictionary<GunDefinition, GunModel> models = new Dictionary<GunDefinition, GunModel>();
        private readonly Dictionary<GunModel, HandPose> rightGrip = new Dictionary<GunModel, HandPose>();
        private readonly Dictionary<GunModel, HandPose> leftGrip = new Dictionary<GunModel, HandPose>();
        private GunModel inHand;
        private GunDefinition inHandGun;
        private float leftWeight;
        private float kickBack, kickUp;
        private bool haveHold;
        private Vector3 holdPos;                // in the frame's (the player's) own space, so turning carries the gun
        private Quaternion holdRot;             // round with him instead of swinging it through his belly
        private Vector3 holdVel;
        private Vector3 lastVel;
        private bool wasThird = true;

        /// <summary>The gun in his hand right now (null while holstered), and how far it is up (1 = held, aiming).</summary>
        public GunModel InHand { get { return inHand; } }
        public float HoldWeight { get; private set; }
        public float LeftWeight { get { return leftWeight; } }

        private void Awake()
        {
            loadout = GetComponentInParent<Loadout>();
            shooter = GetComponentInParent<PlayerGun>();
            driver = GetComponent<DigbyAnimDriver>();
            pickaxe = GetComponent<DigbyPickaxe>();
            body = GetComponent<FirstPersonBody>();
            frame = transform.parent != null ? transform.parent : transform;
            hips = ArmChain.Deep(transform, "Hips");
            chest = ArmChain.Deep(transform, "Chest");
            gripBone = ArmChain.Deep(transform, "Pickaxe");
            right = ArmChain.Find(transform, "Right", "Pickaxe");
            left = ArmChain.Find(transform, "Left", "LeftGrip");
            if (right != null) right.CaptureRest();          // still the rest pose: the Animator hasn't run yet
            if (left != null) left.CaptureRest();
            // holsters, placed in his rest pose and carried by his hips / chest from then on
            hipStow = MakeStow("Holster_Hip", hips, hipHolster, hipMuzzle, hipTop);
            backStow = MakeStow("Holster_Back", chest, backHolster, backMuzzle, backTop);
        }

        private Vector3 InFrame(Vector3 v)
        {
            return frame.right * v.x + Vector3.up * v.y + frame.forward * v.z;
        }

        private Transform MakeStow(string name, Transform bone, Vector3 offset, Vector3 muzzle, Vector3 top)
        {
            if (bone == null) return null;
            float s = transform.lossyScale.x;
            GameObject go = new GameObject(name);
            go.transform.SetParent(bone, false);
            go.transform.position = bone.position + InFrame(offset) * s;
            go.transform.rotation = Quaternion.LookRotation(InFrame(muzzle).normalized, InFrame(top).normalized);
            return go.transform;
        }

        /// <summary>Re-place both holsters from the settings (the probe / Inspector tweaks them while playing).</summary>
        public void RebuildHolsters()
        {
            if (hipStow != null) Destroy(hipStow.gameObject);
            if (backStow != null) Destroy(backStow.gameObject);
            // in the rest-pose frame of his body: use the bones' current place, his body facing frame.forward
            hipStow = MakeStow("Holster_Hip", hips, hipHolster, hipMuzzle, hipTop);
            backStow = MakeStow("Holster_Back", chest, backHolster, backMuzzle, backTop);
            foreach (KeyValuePair<GunDefinition, GunModel> kv in models)
                if (kv.Value != null && kv.Value != inHand) Stow(kv.Value, kv.Key);
        }

        private void Start()
        {
            // every gun he carries hangs on him from the start
            if (loadout == null || loadout.guns == null) return;
            foreach (GunDefinition g in loadout.guns)
                if (g != null) Stow(ModelFor(g), g);
        }

        private void OnEnable()
        {
            if (shooter != null) shooter.OnShot += Shot;
        }

        private void OnDisable()
        {
            if (shooter != null) shooter.OnShot -= Shot;
        }

        private void Shot(GunDefinition gun)
        {
            kickBack = Mathf.Min(kickBack + gun.viewKickBack, gun.viewKickBack * 2f);
            kickUp = Mathf.Min(kickUp + gun.viewKickUp, gun.viewKickUp * 2f);
            if (inHand != null && inHandGun == gun && (body == null || body.IsThirdPerson)) inHand.Flash();   // first person: the gun view flashes
        }

        private GunModel ModelFor(GunDefinition gun)
        {
            GunModel m;
            if (models.TryGetValue(gun, out m) && m != null) return m;
            if (gun.model == null || gripBone == null) return null;
            GameObject go = Instantiate(gun.model, gripBone, false);
            go.name = gun.displayName;
            m = go.GetComponent<GunModel>();
            if (m == null) m = go.AddComponent<GunModel>();
            m.Init(gameObject.layer, ShadowCastingMode.On, true, shooter != null ? shooter.flashMaterial : null);
            m.SetVisible(true);
            models[gun] = m;
            return m;
        }

        private Transform StowFor(GunDefinition g)
        {
            return g.hands == GunDefinition.Hands.Two ? (backStow != null ? backStow : hipStow) : (hipStow != null ? hipStow : backStow);
        }

        /// <summary>Hang a gun in its holster (one-handed: hip, two-handed: back).</summary>
        private void Stow(GunModel m, GunDefinition g)
        {
            if (m == null) return;
            Transform st = StowFor(g);
            if (st == null) { m.SetVisible(false); return; }
            m.transform.SetParent(st, true);
            m.transform.rotation = m.RootFor(st.rotation);
            m.transform.position += st.position - m.grip.position;
            m.SetTrigger(0f, g.triggerTravel);
            m.SetShadows(ShadowCastingMode.On, true);
            m.SetVisible(true);
        }

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private void LateUpdate()
        {
            if (loadout == null || right == null) return;
            float dt = Time.deltaTime;
            bool third = body == null || body.IsThirdPerson;
            GunDefinition cur = loadout.CurrentGun;
            GunDefinition prev = loadout.GunIn(loadout.PreviousSlot);
            float p = loadout.DrawProgress;
            if (driver != null) driver.SetGunHold(cur == null ? 0 : cur.hands == GunDefinition.Hands.Two ? 2 : 1);
            if (cur != null && pickaxe != null && pickaxe.InHand) pickaxe.SetInHand(false);   // switched mid-dig: back it goes

            // ---- what the right hand is doing this frame
            //   reach:   going to a holster to fetch `gun` (t 0..1), the gun still hangs there
            //   carry:   gun in hand, from the holster (t 0) to held (t 1), or back (put away)
            GunDefinition gun = null;
            bool carrying = false, putting = false;
            float t = 1f;
            bool switchGun = cur != null && prev != null && prev != cur;
            float share = switchGun ? putAwayShare : 0f;
            if (cur == null)
            {
                if (prev != null && p < 1f)
                {
                    gun = prev; carrying = true; putting = true; t = 1f - p;        // putting the gun away for the pickaxe
                }
            }
            else if (switchGun && p < share)
            {
                gun = prev; carrying = true; putting = true; t = 1f - p / share;   // the old gun goes back first
            }
            else
            {
                gun = cur;
                float q = share > 0f ? (p - share) / (1f - share) : p;
                if (q < grabAt) { carrying = false; t = q / grabAt; }             // reaching for the holster
                else { carrying = true; t = (q - grabAt) / (1f - grabAt); }      // bringing it up
            }

            GunModel m = gun != null ? ModelFor(gun) : null;
            // who is in the hand: only the gun being carried; everything else hangs in its holster
            GunModel want = carrying ? m : null;
            if (want != inHand)
            {
                if (inHand != null) Stow(inHand, inHandGun);
                inHand = want;
                inHandGun = want != null ? gun : null;
                if (inHand != null)
                {
                    inHand.transform.SetParent(gripBone, true);
                    wasThird = !third;                          // force the shadow setting below
                }
            }
            if (m == null)
            {
                HoldWeight = 0f;
                leftWeight = Mathf.MoveTowards(leftWeight, 0f, dt / 0.1f);
                haveHold = false;
                if (body != null) body.SetArmsHidden(false, false);
                return;
            }
            if (inHand != null && third != wasThird)
            {
                inHand.SetShadows(third ? ShadowCastingMode.On : ShadowCastingMode.ShadowsOnly, true);
                wasThird = third;
            }

            // ---- where the gun is held (aiming), with a little lag and bob so it moves with him
            Transform aim = shooter != null ? shooter.aim : null;
            Vector3 aimFwd = aim != null ? aim.forward : frame.forward;
            Vector3 flat = Vector3.ProjectOnPlane(aimFwd, Vector3.up);
            if (flat.sqrMagnitude < 1e-6f) flat = frame.forward;
            flat.Normalize();
            Vector3 sideR = Vector3.Cross(Vector3.up, flat);                  // his right
            float s = transform.lossyScale.x;
            kickBack = Mathf.Lerp(kickBack, 0f, 1f - Mathf.Exp(-14f * dt));
            kickUp = Mathf.Lerp(kickUp, 0f, 1f - Mathf.Exp(-12f * dt));
            bool twoHands = gun.hands == GunDefinition.Hands.Two && m.foregrip != null;
            Vector3 targetPos;
            Quaternion targetRot;
            if (twoHands && left != null && hips != null)
            {
                float pitch = Mathf.Clamp(Vector3.SignedAngle(flat, aimFwd, sideR) * hipPitchFollow, -hipPitchMax, hipPitchMax);
                Vector3 dir = Quaternion.AngleAxis(-hipYawIn, Vector3.up) * flat;
                Vector3 r2 = Vector3.Cross(Vector3.up, dir);
                dir = Quaternion.AngleAxis(pitch, r2) * dir;
                targetRot = Quaternion.LookRotation(dir, Vector3.ProjectOnPlane(Vector3.up, dir));
                targetPos = hips.position + (sideR * hipRight + flat * hipForward + Vector3.up * hipUp) * s;
            }
            else
            {
                Vector3 up = Vector3.ProjectOnPlane(Vector3.up, aimFwd).normalized;
                Vector3 side = Vector3.Cross(up, aimFwd);
                targetRot = Quaternion.LookRotation(aimFwd, up);
                targetPos = right.upper.position + (aimFwd * oneHandOut - up * oneHandDown - side * oneHandIn) * s;
            }
            PlayerMotor motor = shooter != null ? shooter.motor : null;
            Vector3 vel = motor != null ? motor.Velocity : Vector3.zero;
            targetPos += Vector3.up * Mathf.Clamp(vel.y * airLift, -0.06f, 0.06f) * s;
            // the spring works in the player's own space: turning carries the gun round with him, and only changes
            // in his speed (start, stop, jump, land, dash) push it about
            Vector3 targetLocal = frame.InverseTransformPoint(targetPos);
            Quaternion targetRotLocal = Quaternion.Inverse(frame.rotation) * targetRot;
            if (!haveHold)
            {
                holdPos = targetLocal;
                holdRot = targetRotLocal;
                holdVel = Vector3.zero;
                lastVel = vel;
                haveHold = true;
            }
            else
            {
                Vector3 dv = frame.InverseTransformVector(vel - lastVel);
                lastVel = vel;
                if (dv.sqrMagnitude > 30f * 30f) dv = Vector3.zero;                       // teleported / launched
                holdVel -= dv * swing;
                // a soft spring: follows quickly, overshoots a touch
                Vector3 acc = (targetLocal - holdPos) * follow * follow - holdVel * (1.6f * follow);
                holdVel += acc * dt;
                holdPos += holdVel * dt;
                if ((targetLocal - holdPos).sqrMagnitude > 0.04f * s * s)                   // never more than 20 cm off
                    holdPos = targetLocal + (holdPos - targetLocal).normalized * 0.2f * s;
                holdRot = Quaternion.Slerp(holdRot, targetRotLocal, 1f - Mathf.Exp(-turnFollow * dt));
            }
            Vector3 holdWorld = frame.TransformPoint(holdPos);
            Quaternion holdRotWorld = frame.rotation * holdRot;
            Vector3 gunFwd = holdRotWorld * Vector3.forward;
            Vector3 gunRight = holdRotWorld * Vector3.right;
            Vector3 heldPos = holdWorld - gunFwd * kickBack * s * 1.5f;
            Quaternion heldRot = Quaternion.AngleAxis(-kickUp, gunRight) * holdRotWorld;

            // ---- the right hand's target: the holster, the hold, or on the way between
            Transform st = StowFor(gun);
            Vector3 stowGrip = st != null ? st.position : heldPos;
            Quaternion stowRot = st != null ? st.rotation : heldRot;
            Vector3 gripPos;
            Quaternion gripRot;
            float w;
            float k = Smooth(t);
            if (!carrying)
            {
                // reaching for the holster: from the animated arm to the gun's grip there
                gripPos = stowGrip;
                gripRot = stowRot;
                w = k;
            }
            else
            {
                gripPos = Vector3.Lerp(stowGrip, heldPos, k) + Vector3.up * Mathf.Sin(k * Mathf.PI) * 0.12f * s;
                gripRot = Quaternion.Slerp(stowRot, heldRot, k);
                w = putting ? Mathf.Clamp01(t / 0.25f) : 1f;                // putting away: the arm lets go at the end
            }
            HoldWeight = carrying ? k : 0f;

            // place the gun at the target first and note where its markers end up, then the arms reach for them (note
            // them first: the gun hangs on his right hand, so it moves when the right arm does)
            Vector3 forePos = Vector3.zero, foreBack = -gunFwd;
            Quaternion foreRot = Quaternion.identity;
            bool hasFore = false;
            Vector3 hp;
            Quaternion hr;
            if (carrying)
            {
                m.transform.rotation = m.RootFor(gripRot);
                m.transform.position += gripPos - m.grip.position;
                hasFore = m.foregrip != null;
                if (hasFore)
                {
                    forePos = m.foregrip.position;
                    foreRot = GunModel.HandOn(m.foregrip);
                    foreBack = -m.foregrip.forward;
                }
                right.HandForGrip(m.grip.position, GunModel.HandOn(m.grip), out hp, out hr);
            }
            else
                right.HandForGrip(m.grip.position, GunModel.HandOn(m.grip), out hp, out hr);
            Vector3 pole = sideR * 0.6f - Vector3.up + -flat * 0.3f;
            right.Solve(hp, hr, pole, w);

            // fingers: closed round the grip (solved once per gun), trigger finger on the trigger
            float trig = shooter != null && carrying && !putting && t >= 1f ? shooter.TriggerAmount : 0f;
            if (carrying && w > 0f)
            {
                inHand.PlaceByGrip(gripBone.position, gripBone.rotation * GunModel.ToHand);
                HandPose g;
                if (!rightGrip.TryGetValue(m, out g))
                {
                    List<Vector3> tris = GripSolver.TrianglesNear(m, m.grip.position, 0.24f * s);
                    g = GripSolver.Wrap(right, tris, HandPose.WideOpen(), new[] { true, false, true, true, true });
                    GripSolver.AimIndex(right, g, GripSolver.TriggerPoint(m));
                    rightGrip[m] = g;
                }
                HandPose hpose = g;
                if (trig > 0f)
                {
                    hpose = g.Clone();
                    hpose.curl[HandPose.Index] += TriggerPull(gun) * trig;
                }
                right.SetHand(hpose, w);
            }
            else if (!carrying && w > 0f)
            {
                right.SetHand(HandPose.Open(), w * k);                         // opening to take hold
            }
            if (inHand != null) inHand.SetTrigger(trig, gun.triggerTravel);

            // ---- left hand on the front grip (two-handed, once the gun is up)
            bool throwing = driver != null && driver.ThrowActive;
            bool leftOn = leftHandOnGun && twoHands && carrying && !putting && k > 0.6f && !throwing;
            leftWeight = Mathf.MoveTowards(leftWeight, leftOn ? 1f : 0f, dt / 0.1f);
            if (left != null && leftWeight > 0f && hasFore && inHand != null)
            {
                // the gun has been moved by the right arm: read its front grip again
                forePos = m.foregrip.position;
                foreRot = GunModel.HandOn(m.foregrip);
                foreBack = -m.foregrip.forward;
                Vector3 lp;
                Quaternion lr;
                left.HandForGrip(forePos, foreRot, out lp, out lr);
                // his arms are short: if he can't reach the front grip, the hand slides back along the gun
                float reach = left.Reach * 0.98f;
                float slide = 0f, max = leftSlideBack * s;
                for (int i = 0; i < 8 && Vector3.Distance(left.upper.position, lp + foreBack * slide) > reach && slide < max; i++)
                    slide = Mathf.Min(max, slide + max / 6f);
                lp += foreBack * slide;
                left.Solve(lp, lr, -sideR * 0.7f - Vector3.up * 0.8f - flat * 0.1f, leftWeight);
                HandPose lg;
                if (!leftGrip.TryGetValue(m, out lg))
                {
                    List<Vector3> tris = GripSolver.TrianglesNear(m, m.foregrip.position, 0.22f * s);
                    lg = GripSolver.Wrap(left, tris, HandPose.WideOpen(), new[] { true, true, true, true, true });
                    leftGrip[m] = lg;
                }
                left.SetHand(lg, leftWeight);
            }

            if (body != null) body.SetArmsHidden(!third && w > 0f, !third && leftWeight > 0f);
            if (third && shooter != null && carrying && !putting) shooter.SetMuzzle(m.muzzle, null);
        }

        /// <summary>Extra curl of the index finger's three joints at a full trigger pull (degrees).</summary>
        public static Vector3 TriggerPull(GunDefinition g)
        {
            float k = g.fingerHold.x - g.fingerPull.x, mjoint = g.fingerHold.y - g.fingerPull.y;
            return new Vector3(Mathf.Max(2f, k), Mathf.Max(10f, mjoint), Mathf.Max(6f, 0.6f * mjoint));
        }
    }
}
