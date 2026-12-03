using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaftAttack
{
    /// <summary>
    /// Digby's body holding his guns (what other players see; you see it in the third-person test view and in your
    /// shadow). Each frame, after the animation:
    ///   one-handed gun   right arm stretched out toward where you aim
    ///   two-handed gun   (11-17, Jack: both hands on every gun but the pistol) held up at his chest with both
    ///                    hands, the stock against his chest, the chest turned 20 degrees right, the left hand on the
    ///                    magazine. His belly / chest sticks out half a metre and his arms are short: lower or further
    ///                    out and the hands can't reach (measured in Play mode, 160 positions). 11-16 it was one-handed
    ///                    at the hip; Left Hand On Gun off gives that back. When he moves about (running, sliding,
    ///                    jumping) the hold goes with his shoulders, and leaning forward it tips down with his chest, so
    ///                    the gun stays at his chest instead of coming up to his face; if a hand still can't reach, the
    ///                    gun comes back toward him until both can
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

        [Header("Two-handed: both hands on the gun, up at his chest (metres from his hips: his right / up / forward)")]
        [Tooltip("Where his right hand holds the grip (11-17, picked from 160 positions measured in Play mode: lower or " +
                 "further out and his short arms can't reach round his belly / chest): to his right of his middle...")]
        public float holdRight = 0.12f;
        [Tooltip("...above his hips...")]
        public float holdUp = 0.52f;
        [Tooltip("...and in front of them: just in front of his chest, the stock against it.")]
        public float holdForward = 0.52f;
        [Tooltip("How much the hold goes with his shoulders when he moves about (leaning forward running, back sliding, " +
                 "rising jumping): 1 = all of it, so his arms reach it like standing still; 0 = fixed above his hips.")]
        [Range(0f, 1f)] public float followShoulders = 1f;
        [Tooltip("Leaning forward (running) the hold tips down with his chest by this share, so the gun stays low at his " +
                 "chest instead of coming up to his face.")]
        [Range(0f, 1f)] public float leanTip = 1f;
        [Tooltip("Leaning back (sliding) it tips up by this share, so the gun stays off his belly without coming up to his face.")]
        [Range(0f, 1f)] public float leanBackTip = 0.5f;
        [Tooltip("Share of that tip the gun's muzzle takes too (dips a little running, lifts a little sliding).")]
        [Range(0f, 1f)] public float gunTip = 0.5f;
        [Tooltip("When a hand can't reach its place on the gun (he leans, twists or slides away from it), the gun comes " +
                 "back toward his shoulders until both can, instead of a hand letting go of it.")]
        public bool keepInReach = true;
        [Tooltip("The barrel points this much across him, to his left (degrees), toward his left hand.")]
        public float holdYawIn = 15f;
        [Tooltip("Share of your look up / down the barrel follows.")]
        public float holdPitchFollow = 0.45f;
        [Tooltip("Most the barrel tips up or down (degrees).")]
        public float holdPitchMax = 25f;
        [Tooltip("Left hand on the front grip (11-17, Jack: both hands on every gun but the pistol).")]
        public bool leftHandOnGun = true;
        [Tooltip("If his left hand can't reach the Foregrip it slides back along the gun, at most this far (metres): on " +
                 "the rifle that's the magazine.")]
        public float leftSlideBack = 0.16f;
        [Tooltip("Which way his elbows point while holding a gun (his right / up / forward): down and a little out keeps " +
                 "the upper arms from twisting.")]
        public Vector3 rightElbow = new Vector3(0.6f, -1f, -0.3f);
        public Vector3 leftElbow = new Vector3(-0.7f, -0.9f, -0.1f);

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
        [Tooltip("Share of a shot's kick back a two-handed gun gets: its stock is against his chest, so it can't go far " +
                 "back (the full kick pushed it into his chest).")]
        [Range(0f, 1f)] public float twoHandKickBack = 0.4f;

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
        private Vector3 shoulderRest;       // the middle of his shoulders from his hips in his rest pose (right/up/forward, m)
        private Vector3 chestUp;            // the chest bone's own axis that points straight up in his rest pose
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
        /// <summary>How far the left hand is from where it wanted to be (it can't reach) and how far back along the gun it
        /// slid, metres (for testing).</summary>
        public float LeftMiss { get; private set; }
        public float RightMiss { get; private set; }
        public float LeftSlide { get; private set; }
        /// <summary>How far the middle of his shoulders has moved from his rest pose this frame, from his hips (his right /
        /// up / forward, metres).</summary>
        public Vector3 ShoulderShift { get; private set; }
        /// <summary>How far his chest is tipped from his rest pose this frame (degrees: forward, to his right).</summary>
        public Vector2 ChestTilt { get; private set; }
        /// <summary>How far the gun was brought back toward his shoulders this frame so both hands reach it (metres).</summary>
        public float ReachShift { get; private set; }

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
            if (hips != null && right != null && left != null)
            {
                Vector3 m0 = (right.upper.position + left.upper.position) * 0.5f - hips.position;
                shoulderRest = new Vector3(Vector3.Dot(m0, frame.right), m0.y, Vector3.Dot(m0, frame.forward));
            }
            if (chest != null) chestUp = Quaternion.Inverse(chest.rotation) * Vector3.up;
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
            if (driver != null)   // 2 turns his chest for the left hand's reach: only when it really goes on the gun
                driver.SetGunHold(cur == null ? 0 : cur.hands == GunDefinition.Hands.Two && leftHandOnGun ? 2 : 1);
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
                float pitch = Mathf.Clamp(Vector3.SignedAngle(flat, aimFwd, sideR) * holdPitchFollow, -holdPitchMax, holdPitchMax);
                Vector3 dir = Quaternion.AngleAxis(-holdYawIn, Vector3.up) * flat;
                Vector3 r2 = Vector3.Cross(Vector3.up, dir);
                dir = Quaternion.AngleAxis(pitch, r2) * dir;
                targetRot = Quaternion.LookRotation(dir, Vector3.ProjectOnPlane(Vector3.up, dir));
                Vector3 hold = (sideR * holdRight + flat * holdForward + Vector3.up * holdUp) * s;
                targetPos = hips.position + hold;
                if (followShoulders > 0f)
                {
                    // he moves about (leaning forward running, back sliding, rising jumping): the hold goes with his
                    // shoulders, so his arms reach it like standing still, and tips with his chest (all the way leaning
                    // forward, so the gun stays low at his chest; half leaning back, so it stays off his belly). Fixed
                    // above his hips, running brought his head down onto the gun and jumping or sliding his arms
                    // couldn't reach it
                    Vector3 restMid = sideR * shoulderRest.x + Vector3.up * shoulderRest.y + flat * shoulderRest.z;
                    Vector3 mid = (right.upper.position + left.upper.position) * 0.5f;
                    float lean = 0f;
                    if (chest != null)
                    {
                        Vector3 u = chest.rotation * chestUp;
                        lean = Vector3.SignedAngle(Vector3.up, Vector3.ProjectOnPlane(u, sideR), sideR);
                        ChestTilt = new Vector2(lean, -Vector3.SignedAngle(Vector3.up, Vector3.ProjectOnPlane(u, flat), flat));
                    }
                    float down = lean >= 0f ? Mathf.Min(lean, 60f) * leanTip : Mathf.Max(lean, -60f) * leanBackTip;
                    targetPos = Vector3.Lerp(targetPos, mid + Quaternion.AngleAxis(down, sideR) * (hold - restMid), followShoulders);
                    targetRot = Quaternion.AngleAxis(down * gunTip * followShoulders, sideR) * targetRot;
                    Vector3 shift = mid - hips.position - restMid;
                    ShoulderShift = new Vector3(Vector3.Dot(shift, sideR), shift.y, Vector3.Dot(shift, flat));
                }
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
            Vector3 heldPos = holdWorld - gunFwd * kickBack * s * 1.5f * (twoHands ? twoHandKickBack : 1f);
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
                // on the way it arcs up, and out to his side for the back holster, so the gun goes round his belly
                // instead of through it
                float arc = Mathf.Sin(k * Mathf.PI);
                gripPos = Vector3.Lerp(stowGrip, heldPos, k) + Vector3.up * arc * 0.12f * s +
                          (st == backStow ? sideR * arc * 0.22f * s : Vector3.zero);
                gripRot = Quaternion.Slerp(stowRot, heldRot, k);
                w = putting ? Mathf.Clamp01(t / 0.25f) : 1f;                // putting away: the arm lets go at the end
            }
            HoldWeight = carrying ? k : 0f;
            bool throwing = driver != null && driver.ThrowActive;
            bool leftOn = leftHandOnGun && twoHands && carrying && !putting && k > 0.6f && !throwing;
            leftWeight = Mathf.MoveTowards(leftWeight, leftOn ? 1f : 0f, dt / 0.1f);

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
                right.HandForGrip(m.HandPoint, GunModel.HandOn(m.grip), out hp, out hr);
                ReachShift = 0f;
                if (keepInReach && !putting)
                {
                    // his arms are short: if he leans, twists or slides away from the hold so a hand can't reach its
                    // place on the gun, the gun comes back toward his shoulders until both can (not a hand letting go)
                    Vector3 d = ReachFix(hp, hasFore && left != null ? leftWeight : 0f, forePos, foreRot, foreBack, s);
                    m.transform.position += d;
                    forePos += d;
                    hp += d;
                    ReachShift = d.magnitude;
                }
            }
            else
                right.HandForGrip(m.HandPoint, GunModel.HandOn(m.grip), out hp, out hr);
            Vector3 pole = sideR * rightElbow.x + Vector3.up * rightElbow.y + flat * rightElbow.z;
            right.Solve(hp, hr, pole, w);
            RightMiss = w >= 1f ? Vector3.Distance(right.hand.position, hp) : 0f;

            // fingers: closed round the grip (solved once per gun), trigger finger on the trigger
            float trig = shooter != null && carrying && !putting && t >= 1f ? shooter.TriggerAmount : 0f;
            if (carrying && w > 0f)
            {
                inHand.PlaceByHand(gripBone.position, gripBone.rotation * GunModel.ToHand);
                HandPose g;
                if (!rightGrip.TryGetValue(m, out g))
                {
                    g = GripSolver.GripFor(right, m, m.grip, true);       // also sets where the hand sits on it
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
                left.Solve(lp, lr, sideR * leftElbow.x + Vector3.up * leftElbow.y + flat * leftElbow.z, leftWeight);
                LeftMiss = Vector3.Distance(left.hand.position, lp);
                LeftSlide = slide;
                HandPose lg;
                if (!leftGrip.TryGetValue(m, out lg))
                {
                    lg = GripSolver.GripFor(left, m, m.foregrip, false);
                    leftGrip[m] = lg;
                }
                left.SetHand(lg, leftWeight);
            }

            if (body != null) body.SetArmsHidden(!third && w > 0f, !third && leftWeight > 0f);
            if (third && shooter != null && carrying && !putting) shooter.SetMuzzle(m.muzzle, null);
        }

        /// <summary>How far to move the gun so his right hand reaches the grip and his left (weight lw) the front grip,
        /// slid back along the gun as far as it may go: pulled toward each shoulder in turn until both are in reach.</summary>
        private Vector3 ReachFix(Vector3 hp, float lw, Vector3 forePos, Quaternion foreRot, Vector3 foreBack, float s)
        {
            Vector3 d = Vector3.zero;
            Vector3 sR = right.upper.position, sL = Vector3.zero, lp = Vector3.zero;
            float rR = right.Reach * 0.98f, rL = 0f;
            if (lw > 0f)
            {
                Quaternion lr;
                left.HandForGrip(forePos, foreRot, out lp, out lr);
                lp += foreBack * leftSlideBack * s;
                sL = left.upper.position;
                rL = left.Reach * 0.98f;
            }
            for (int i = 0; i < 8; i++)
            {
                Vector3 e = hp + d - sR;
                float over = e.magnitude - rR;
                if (over > 0f) d -= e.normalized * over;
                if (lw <= 0f) break;
                e = lp + d - sL;
                over = e.magnitude - rL;
                if (over > 0f) d -= e.normalized * over * lw;
            }
            return d;
        }

        /// <summary>Extra curl of the index finger's three joints at a full trigger pull (degrees).</summary>
        public static Vector3 TriggerPull(GunDefinition g)
        {
            float k = g.fingerHold.x - g.fingerPull.x, mjoint = g.fingerHold.y - g.fingerPull.y;
            return new Vector3(Mathf.Max(2f, k), Mathf.Max(10f, mjoint), Mathf.Max(6f, 0.6f * mjoint));
        }
    }
}
