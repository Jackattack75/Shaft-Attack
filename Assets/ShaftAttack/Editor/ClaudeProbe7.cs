using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using ShaftAttack;

/// <summary>
/// TEMPORARY test probe (Claude, 11-16, gun hold / fingers work). Delete after use.
/// Does nothing unless Assets/ShaftAttack/_ClaudeShots~/probe_done.txt says "wait" when Play starts. Then it runs
/// _ClaudeShots~/probe.txt, lines "time action args" (time = Time.timeSinceLevelLoad, scaled), one step per editor tick,
/// logs to probe_log.txt and writes "done" to probe_done.txt at the end.
/// Actions: keys K,K|none (W A S D V Q C Ctrl Shift Space 1-5, LMB RMB) - tap K - timescale x - pitch deg - yaw deg -
/// view fp|behind|front - slot n - set Comp field v [v v] - call Comp method - tp x y z - shot name[@cam] -
/// clip tag - cliptrack on|off tag - info tag - fingers tag - log text - stop.
/// Caves (12-02): newmap seed (0 = random; builds a new world while playing) - cavedump tag (caves_tag.txt: every
/// passage's middle line) - cavetp path t (stand in cave passage <path> at t 0..1, facing along it) -
/// xray name top|side|front cut (the rock alone, cut open at that height / x / z) - caveview path dist (stand on the
/// ground that far back from a cave's opening, facing it).
/// Big world (12-02, later): terrainset field v [v v] (a SmoothTerrain setting, then newmap to use it) - lamp on|off -
/// lampset intensity range angle inner - depthlog on|off tag (when the player reaches each rock layer, and swings) -
/// perf tag (average frame time of the last 120 frames, terrain stats) - dark tag (the darkness settings, light at
/// the player).
/// Cameras: (none) = the game's active camera with its overlay stack; side left front back q ql bq top low hand handin
/// handtop lhand (around Digby's body, a light on the camera); vm vmin vmtop (first-person arms only).
/// </summary>
[InitializeOnLoad]
public static class ClaudeProbe7
{
    private static string Dir { get { return Path.Combine(Application.dataPath, "ShaftAttack/_ClaudeShots~"); } }

    private class Step
    {
        public float t;
        public string action;
        public string[] args;
        public string line;
    }

    private static List<Step> steps;
    private static int next;
    private static bool running;
    private static bool ranThisPlay;
    private static int shotNo;
    private static readonly HashSet<Key> held = new HashSet<Key>();
    private static readonly Dictionary<Key, int> taps = new Dictionary<Key, int>();
    private static bool lmb, rmb;
    private static int lmbTap, rmbTap;
    private static bool inputSet;
    private static InputSettings.BackgroundBehavior oldBg;
    private static InputSettings.EditorInputBehaviorInPlayMode oldEd;
    private static bool stopAfter;

    private static bool tracking;
    private static string trackTag;
    private static int trackTicks;
    private static readonly Dictionary<string, Vector2> trackMax = new Dictionary<string, Vector2>();
    private static readonly Dictionary<string, float> trackWorstAt = new Dictionary<string, float>();
    private static readonly Dictionary<string, Vector3> trackWorstPos = new Dictionary<string, Vector3>();

    // scene objects
    private static PlayerMotor motor;
    private static PlayerLook look;
    private static Loadout loadout;
    private static PlayerGun shooter;
    private static ThirdPersonView tpv;
    private static GunViewmodel vm;
    private static DigbyGunHold hold;
    private static DigbyAnimDriver driver;
    private static Transform body;

    static ClaudeProbe7()
    {
        EditorApplication.update += Tick;
        EditorApplication.playModeStateChanged += s =>
        {
            if (s == PlayModeStateChange.ExitingPlayMode && running) Finish("play stopped early");
            if (s == PlayModeStateChange.EnteredPlayMode || s == PlayModeStateChange.EnteredEditMode)
            {
                ranThisPlay = false;
                running = false;
            }
        };
    }

    private static void Log(string s)
    {
        try { File.AppendAllText(Path.Combine(Dir, "probe_log.txt"), s + "\n"); } catch (Exception) { }
    }

    private static string F(float v, string fmt = "0.000") { return v.ToString(fmt, CultureInfo.InvariantCulture); }
    private static string V(Vector3 v) { return F(v.x) + "," + F(v.y) + "," + F(v.z); }
    private static float P(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying || EditorApplication.isPaused) return;
        if (!running)
        {
            if (ranThisPlay) return;
            string done = Path.Combine(Dir, "probe_done.txt");
            if (!File.Exists(done) || File.ReadAllText(done).Trim() != "wait") { ranThisPlay = true; return; }
            motor = UnityEngine.Object.FindFirstObjectByType<PlayerMotor>();
            if (motor == null || Time.timeSinceLevelLoad < 0.2f) return;
            Begin();
            return;
        }
        try
        {
            ApplyInput();
            if (tracking) Track();
            if (Time.frameCount != lastFrame)
            {
                lastFrame = Time.frameCount;
                frameMs[frameIdx++ % frameMs.Length] = Time.unscaledDeltaTime * 1000f;
            }
            if (depthOn) DepthTick();
            if (next < steps.Count && Time.timeSinceLevelLoad >= steps[next].t)
            {
                Step s = steps[next++];
                try { Run(s); }
                catch (Exception e) { Log(F(Time.timeSinceLevelLoad) + " ERROR in '" + s.line + "': " + e.GetType().Name + " " + e.Message + " " + e.StackTrace.Split('\n')[0]); }
            }
            if (next >= steps.Count) Finish("done");
        }
        catch (Exception e)
        {
            Log("ERROR tick: " + e);
            Finish("error");
        }
    }

    private static void Begin()
    {
        ranThisPlay = true;
        running = true;
        next = 0;
        shotNo = 0;
        stopAfter = false;
        held.Clear();
        taps.Clear();
        lmb = rmb = false;
        lmbTap = rmbTap = 0;
        tracking = false;
        File.WriteAllText(Path.Combine(Dir, "probe_done.txt"), "running");
        File.WriteAllText(Path.Combine(Dir, "probe_log.txt"), "probe7 start " + DateTime.Now.ToString("HH:mm:ss") + "\n");
        steps = new List<Step>();
        foreach (string raw in File.ReadAllLines(Path.Combine(Dir, "probe.txt")))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            string[] w = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (w.Length < 2) continue;
            Step s = new Step { t = P(w[0]), action = w[1], line = line };
            s.args = new string[w.Length - 2];
            Array.Copy(w, 2, s.args, 0, s.args.Length);
            steps.Add(s);
        }
        look = motor.GetComponent<PlayerLook>();
        loadout = motor.GetComponent<Loadout>();
        shooter = motor.GetComponent<PlayerGun>();
        tpv = motor.GetComponent<ThirdPersonView>();
        vm = motor.GetComponent<GunViewmodel>();
        hold = motor.GetComponentInChildren<DigbyGunHold>();
        driver = motor.GetComponentInChildren<DigbyAnimDriver>();
        body = hold != null ? hold.transform : null;
        oldBg = InputSystem.settings.backgroundBehavior;
        oldEd = InputSystem.settings.editorInputBehaviorInPlayMode;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        inputSet = true;
        Log("steps " + steps.Count + " | player " + motor.name + " hold " + (hold != null) + " vm " + (vm != null) + " tpv " + (tpv != null) +
            " | t " + F(Time.timeSinceLevelLoad));
    }

    private static void Finish(string why)
    {
        if (inputSet)
        {
            InputSystem.settings.backgroundBehavior = oldBg;
            InputSystem.settings.editorInputBehaviorInPlayMode = oldEd;
            inputSet = false;
            if (Keyboard.current != null) InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState());
            if (Mouse.current != null) InputSystem.QueueStateEvent(Mouse.current, new MouseState());
        }
        Time.timeScale = 1f;
        running = false;
        Log("finish: " + why);
        try { File.WriteAllText(Path.Combine(Dir, "probe_done.txt"), "done"); } catch (Exception) { }
        if (stopAfter && EditorApplication.isPlaying) EditorApplication.isPlaying = false;
    }

    // ------------------------------------------------------------------ input

    private static bool ParseKey(string n, out Key k)
    {
        switch (n)
        {
            case "Ctrl": k = Key.LeftCtrl; return true;
            case "Shift": k = Key.LeftShift; return true;
            case "Space": k = Key.Space; return true;
            case "1": k = Key.Digit1; return true;
            case "2": k = Key.Digit2; return true;
            case "3": k = Key.Digit3; return true;
            case "4": k = Key.Digit4; return true;
            case "5": k = Key.Digit5; return true;
        }
        return Enum.TryParse(n, true, out k);
    }

    private static void ApplyInput()
    {
        List<Key> keys = new List<Key>(held);
        List<Key> ended = new List<Key>();
        foreach (KeyValuePair<Key, int> kv in taps)
        {
            if (kv.Value > 0) keys.Add(kv.Key);
            else ended.Add(kv.Key);
        }
        foreach (Key k in ended) taps.Remove(k);
        foreach (Key k in new List<Key>(taps.Keys)) taps[k] = taps[k] - 1;
        if (Keyboard.current != null) InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState(keys.ToArray()));
        bool l = lmb || lmbTap > 0, r = rmb || rmbTap > 0;
        if (lmbTap > 0) lmbTap--;
        if (rmbTap > 0) rmbTap--;
        if (Mouse.current != null)
            InputSystem.QueueStateEvent(Mouse.current, new MouseState().WithButton(MouseButton.Left, l).WithButton(MouseButton.Right, r));
    }

    // ------------------------------------------------------------------ steps

    private static void Run(Step s)
    {
        string a0 = s.args.Length > 0 ? s.args[0] : "";
        switch (s.action)
        {
            case "keys":
                held.Clear();
                lmb = rmb = false;
                if (a0 != "none")
                    foreach (string n in a0.Split(','))
                    {
                        if (n == "LMB") { lmb = true; continue; }
                        if (n == "RMB") { rmb = true; continue; }
                        Key k;
                        if (ParseKey(n, out k)) held.Add(k);
                    }
                Log(F(Time.timeSinceLevelLoad) + " keys " + a0);
                break;
            case "tap":
                if (a0 == "LMB") lmbTap = 3;
                else if (a0 == "RMB") rmbTap = 3;
                else
                {
                    Key k;
                    if (ParseKey(a0, out k)) taps[k] = 3;
                }
                Log(F(Time.timeSinceLevelLoad) + " tap " + a0);
                break;
            case "timescale":
                Time.timeScale = P(a0);
                break;
            case "pitch":
                if (look != null)
                {
                    FieldInfo f = typeof(PlayerLook).GetField("pitch", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f != null) f.SetValue(look, P(a0));
                    Transform pivot = motor.cameraPivot;
                    if (pivot != null) pivot.localRotation = Quaternion.Euler(P(a0), 0f, 0f);
                }
                break;
            case "yaw":
                motor.transform.rotation = Quaternion.Euler(0f, P(a0), 0f);
                break;
            case "view":
                if (tpv != null)
                    tpv.view = a0 == "fp" ? ThirdPersonView.View.FirstPerson : a0 == "front" ? ThirdPersonView.View.Front : ThirdPersonView.View.Behind;
                Log(F(Time.timeSinceLevelLoad) + " view " + a0);
                break;
            case "slot":
                loadout.Select(int.Parse(a0));
                Log(F(Time.timeSinceLevelLoad) + " slot " + a0);
                break;
            case "tp":
                motor.Teleport(new Vector3(P(s.args[0]), P(s.args[1]), P(s.args[2])));
                break;
            case "set":
                Set(s.args);
                break;
            case "call":
                Call(s.args);
                break;
            case "shot":
                Shot(a0);
                break;
            case "clip":
                Log(F(Time.timeSinceLevelLoad) + " clip " + a0 + " | " + ClipText(Clip()) + " | " + State());
                break;
            case "cliptrack":
                if (a0 == "on")
                {
                    tracking = true;
                    trackTag = s.args.Length > 1 ? s.args[1] : "";
                    trackTicks = 0;
                    trackMax.Clear();
                    trackWorstAt.Clear();
                    trackWorstPos.Clear();
                }
                else
                {
                    tracking = false;
                    StringBuilder b = new StringBuilder();
                    foreach (KeyValuePair<string, Vector2> kv in trackMax)
                        b.Append(kv.Key + " " + (int)kv.Value.x + "/" + F(kv.Value.y * 100f, "0.0") + "cm@" + F(trackWorstAt[kv.Key], "0.00") +
                                 (kv.Value.y > 0f && trackWorstPos.ContainsKey(kv.Key) ? " at(R,U,F) " + V(trackWorstPos[kv.Key]) : "") + "  ");
                    Log(F(Time.timeSinceLevelLoad) + " cliptrack " + trackTag + " (" + trackTicks + " ticks) | max " + b);
                }
                break;
            case "info":
                Log(F(Time.timeSinceLevelLoad) + " info " + a0 + " | " + State() + " | " + Extra());
                break;
            case "fingers":
                Log(F(Time.timeSinceLevelLoad) + " fingers " + a0 + " | " + Fingers());
                break;
            case "log":
                Log(F(Time.timeSinceLevelLoad) + " note " + string.Join(" ", s.args));
                break;
            case "measure":
                Measure(a0);
                break;
            case "handshot":
                HandShot(s.args[0], s.args[1], s.args[2]);
                break;
            case "jointshot":
                JointShot(s.args[0], s.args[1], s.args[2]);
                break;
            case "gripdebug":
                GripDebug(a0, s.args.Length > 1 ? s.args[1] : "tp");
                break;
            case "newmap":
                NewMapStep(a0);
                break;
            case "cavedump":
                CaveDump(a0);
                break;
            case "cavetp":
                CaveTp(int.Parse(s.args[0]), P(s.args[1]));
                break;
            case "xray":
                XRay(s.args[0], s.args[1], P(s.args[2]));
                break;
            case "caveview":
                CaveView(int.Parse(s.args[0]), P(s.args[1]));
                break;
            case "terrainset":
                TerrainSet(s.args);
                break;
            case "lamp":
                Lamp(a0 == "on");
                break;
            case "lampset":
                LampSet(s.args);
                break;
            case "depthlog":
                DepthLog(a0 == "on", s.args.Length > 1 ? s.args[1] : "");
                break;
            case "perf":
                Perf(a0);
                break;
            case "dark":
                DarkInfo(a0);
                break;
            case "stop":
                stopAfter = true;
                next = steps.Count;
                break;
            default:
                Log("unknown action " + s.action);
                break;
        }
    }

    private static Component FindComp(string type)
    {
        foreach (Component c in motor.GetComponentsInChildren<Component>(true))
            if (c != null && c.GetType().Name == type) return c;
        return null;
    }

    private static void Set(string[] a)
    {
        Component c = FindComp(a[0]);
        if (c == null) { Log("set: no " + a[0]); return; }
        FieldInfo f = c.GetType().GetField(a[1], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) { Log("set: no field " + a[1]); return; }
        object v;
        Type t = f.FieldType;
        if (t == typeof(float)) v = P(a[2]);
        else if (t == typeof(int)) v = int.Parse(a[2]);
        else if (t == typeof(bool)) v = a[2] == "1" || a[2] == "true";
        else if (t == typeof(Vector3)) v = new Vector3(P(a[2]), P(a[3]), P(a[4]));
        else if (t == typeof(Vector2)) v = new Vector2(P(a[2]), P(a[3]));
        else if (t.IsEnum) v = Enum.Parse(t, a[2]);
        else { Log("set: can't set " + t.Name); return; }
        f.SetValue(c, v);
        Log(F(Time.timeSinceLevelLoad) + " set " + a[0] + "." + a[1] + " = " + string.Join(" ", a, 2, a.Length - 2));
    }

    private static void Call(string[] a)
    {
        Component c = FindComp(a[0]);
        if (c == null) { Log("call: no " + a[0]); return; }
        MethodInfo m = c.GetType().GetMethod(a[1], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
        if (m == null) { Log("call: no method " + a[1]); return; }
        m.Invoke(c, null);
        Log(F(Time.timeSinceLevelLoad) + " call " + a[0] + "." + a[1]);
    }

    private static string State()
    {
        string g = loadout.CurrentGun != null ? loadout.CurrentGun.displayName : "pickaxe";
        return "slot " + loadout.Slot + " " + g + " draw " + F(loadout.DrawProgress, "0.00") +
               " | " + motor.State + " v " + F(motor.Speed, "0.0") + " vy " + F(motor.Velocity.y, "0.0") + (motor.IsGrounded ? " G" : " air") +
               " | " + (tpv != null && tpv.IsThirdPerson ? "TP" : "FP") +
               (hold != null ? " hold " + F(hold.HoldWeight, "0.00") + " left " + F(hold.LeftWeight, "0.00") + " Rmiss " + F(hold.RightMiss * 100f, "0.0") + " Lmiss " + F(hold.LeftMiss * 100f, "0.0") +
                               " Lslide " + F(hold.LeftSlide * 100f, "0.0") + " reach " + F(hold.ReachShift * 100f, "0.0") + " shift " + V(hold.ShoulderShift * 100f) + " tilt " + F(hold.ChestTilt.x, "0.0") + "," + F(hold.ChestTilt.y, "0.0") + " inHand " + (hold.InHand != null ? hold.InHand.name : "-") : "") +
               (vm != null ? " vm " + vm.Showing : "") + " trig " + F(shooter != null ? shooter.TriggerAmount : 0f, "0.00");
    }

    private static string Extra()
    {
        StringBuilder b = new StringBuilder();
        b.Append("dt " + F(Time.unscaledDeltaTime * 1000f, "0") + "ms pos " + V(motor.transform.position) + " yaw " + F(motor.transform.eulerAngles.y, "0"));
        if (body != null) b.Append(" layer " + LayerMask.LayerToName(body.gameObject.layer) + " legYaw " + F(body.localEulerAngles.y, "0"));
        if (body != null)
        {
            Transform rh = ArmChain.Deep(body, "RightHand"), grip = ArmChain.Deep(body, "Pickaxe"), lg = ArmChain.Deep(body, "LeftGrip");
            if (rh != null) b.Append(" | handScale " + F(rh.lossyScale.x));
            if (hold != null && hold.InHand != null)
            {
                GunModel m = hold.InHand;
                if (grip != null) b.Append(" | R grip err " + F(Vector3.Distance(grip.position, m.grip.position) * 100f, "0.0") + "cm");
                if (lg != null && m.foregrip != null)
                    b.Append(" | L fore err " + F(Vector3.Distance(lg.position, m.foregrip.position) * 100f, "0.0") + "cm");
                Transform hips = ArmChain.Deep(body, "Hips");
                if (hips != null)
                {
                    Transform fr = body.parent != null ? body.parent : body;
                    Vector3 d = m.grip.position - hips.position;
                    b.Append(" | grip from hips (R,U,F) " + V(new Vector3(Vector3.Dot(d, fr.right), d.y, Vector3.Dot(d, fr.forward))));
                }
            }
            Transform ru = ArmChain.Deep(body, "RightUpperArm"), lu = ArmChain.Deep(body, "LeftUpperArm");
            if (ru != null && lu != null) b.Append(" | shoulders " + V(ru.position - body.position) + " / " + V(lu.position - body.position));
        }
        if (driver != null) b.Append(" | twoHandTurn " + F(driver.twoHandTurn, "0"));
        return b.ToString();
    }

    private static string Fingers()
    {
        StringBuilder b = new StringBuilder();
        foreach (object o in new object[] { hold, vm })
        {
            if (o == null) continue;
            foreach (string fn in new[] { "rightGrip", "leftGrip" })
            {
                FieldInfo f = o.GetType().GetField(fn, BindingFlags.NonPublic | BindingFlags.Instance);
                if (f == null) continue;
                Dictionary<GunModel, HandPose> d = f.GetValue(o) as Dictionary<GunModel, HandPose>;
                if (d == null) continue;
                foreach (KeyValuePair<GunModel, HandPose> kv in d)
                {
                    if (kv.Key == null || kv.Value == null) continue;
                    b.Append(o.GetType().Name + "." + fn + "[" + kv.Key.name + "] in " + F(kv.Value.thumbIn, "0"));
                    for (int i = 0; i < 5; i++)
                        b.Append(" " + "TIMRP"[i] + "(" + F(kv.Value.curl[i].x, "0") + "," + F(kv.Value.curl[i].y, "0") + "," + F(kv.Value.curl[i].z, "0") + ")");
                    b.Append(" ;; ");
                }
            }
        }
        return b.ToString();
    }

    // ------------------------------------------------------------------ big world, hard rock, darkness (12-02)

    private static int lastFrame = -1;
    private static readonly float[] frameMs = new float[120];
    private static int frameIdx;
    private static bool depthOn;
    private static string depthTag;
    private static float depthStart, depthY0;
    private static int depthLayer = -1, swings, swingsDug, swingsAtLayer;
    private static MinerTools depthTools;
    private static readonly System.Action<bool> onSwing = dug => { swings++; if (dug) swingsDug++; };

    private static void TerrainSet(string[] a)
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        if (st == null) { Log("terrainset: no terrain"); return; }
        FieldInfo f = typeof(SmoothTerrain).GetField(a[0], BindingFlags.Public | BindingFlags.Instance);
        if (f == null) { Log("terrainset: no field " + a[0]); return; }
        Type t = f.FieldType;
        object v;
        if (t == typeof(float)) v = P(a[1]);
        else if (t == typeof(int)) v = int.Parse(a[1]);
        else if (t == typeof(bool)) v = a[1] == "1" || a[1] == "true";
        else if (t == typeof(Vector2)) v = new Vector2(P(a[1]), P(a[2]));
        else if (t == typeof(Vector3)) v = new Vector3(P(a[1]), P(a[2]), P(a[3]));
        else { Log("terrainset: can't set " + t.Name); return; }
        f.SetValue(st, v);
        if (a[0].StartsWith("dark") || a[0] == "caveAmbient" || a[0] == "sunDepth")
        {
            MethodInfo m = typeof(SmoothTerrain).GetMethod("ApplyDarkness", BindingFlags.NonPublic | BindingFlags.Instance);
            if (m != null) m.Invoke(st, null);
        }
        Log(F(Time.timeSinceLevelLoad) + " terrainset " + string.Join(" ", a));
    }

    private static Light Headlamp()
    {
        foreach (Light l in motor.GetComponentsInChildren<Light>(true))
            if (l.name == "Headlamp") return l;
        return null;
    }

    private static void Lamp(bool on)
    {
        Light l = Headlamp();
        if (l == null) { Log("lamp: none"); return; }
        l.enabled = on;
        Log(F(Time.timeSinceLevelLoad) + " lamp " + (on ? "on" : "off"));
    }

    private static void LampSet(string[] a)
    {
        Light l = Headlamp();
        if (l == null) { Log("lampset: none"); return; }
        l.intensity = P(a[0]);
        if (a.Length > 1) l.range = P(a[1]);
        if (a.Length > 2) l.spotAngle = P(a[2]);
        if (a.Length > 3) l.innerSpotAngle = P(a[3]);
        Log(F(Time.timeSinceLevelLoad) + " lampset intensity " + F(l.intensity, "0.0") + " range " + F(l.range, "0") + " angle " +
            F(l.spotAngle, "0") + "/" + F(l.innerSpotAngle, "0") + " shadows " + l.shadows);
    }

    private static string LayerName(Vector3 world)
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        Vector3 p = st.transform.InverseTransformPoint(world);
        int i = st.LayerAt(p.x, p.y, p.z);
        return st.layers != null && i < st.layers.Length ? st.layers[i].name : "?";
    }

    private static void DepthLog(bool on, string tag)
    {
        if (on)
        {
            depthOn = true;
            depthTag = tag;
            depthStart = Time.time;
            depthY0 = motor.transform.position.y;
            depthLayer = -1;
            swings = swingsDug = swingsAtLayer = 0;
            depthTools = motor.GetComponent<MinerTools>();
            if (depthTools != null) depthTools.OnPickaxeSwing += onSwing;
            Log(F(Time.timeSinceLevelLoad) + " depthlog on " + tag + " at y " + F(depthY0, "0.0") + " (" + LayerName(motor.transform.position + Vector3.down * 0.3f) + ")");
        }
        else
        {
            depthOn = false;
            if (depthTools != null) depthTools.OnPickaxeSwing -= onSwing;
            Log(F(Time.timeSinceLevelLoad) + " depthlog off " + depthTag + " | " + F(Time.time - depthStart, "0.0") + " s, down " +
                F(depthY0 - motor.transform.position.y, "0.0") + " m to y " + F(motor.transform.position.y, "0.0") + " | swings " + swings + " (dug " + swingsDug + ")");
        }
    }

    private static void DepthTick()
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        if (st == null) return;
        Vector3 feet = motor.transform.position + Vector3.down * 0.3f;
        Vector3 p = st.transform.InverseTransformPoint(feet);
        int layer = st.LayerAt(p.x, p.y, p.z);
        if (layer == depthLayer) return;
        Log(F(Time.timeSinceLevelLoad) + " depth " + depthTag + " | " + F(Time.time - depthStart, "0.0") + " s: into " + LayerName(feet) +
            " at y " + F(motor.transform.position.y, "0.0") + " (down " + F(depthY0 - motor.transform.position.y, "0.0") + " m) | swings " + swings +
            " (+" + (swings - swingsAtLayer) + ") hardness " + F(st.HardnessAt(feet), "0.0") + " bite scale " + F(st.DigScaleAt(feet), "0.00"));
        depthLayer = layer;
        swingsAtLayer = swings;
    }

    private static void Perf(string tag)
    {
        int n = Mathf.Min(frameIdx, frameMs.Length);
        float sum = 0f, worst = 0f;
        for (int i = 0; i < n; i++) { sum += frameMs[i]; worst = Mathf.Max(worst, frameMs[i]); }
        SmoothTerrain st = SmoothTerrain.Instance;
        int verts = 0, meshes = 0, chunks = 0;
        if (st != null)
            foreach (MeshFilter mf in st.GetComponentsInChildren<MeshFilter>())
            {
                chunks++;
                if (mf.sharedMesh != null && mf.sharedMesh.vertexCount > 0) { verts += mf.sharedMesh.vertexCount; meshes++; }
            }
        Log(F(Time.timeSinceLevelLoad) + " perf " + tag + " | frame avg " + F(n > 0 ? sum / n : 0f, "0.0") + " ms worst " + F(worst, "0.0") +
            " (" + n + " frames) | chunks " + chunks + " with mesh " + meshes + " render verts " + verts +
            (st != null ? " | gen " + F(st.GenerationMs, "0") + " ms caves " + F(st.CaveMs, "0") + " ms | " + st.CaveSummary : "") +
            " | mem " + (GC.GetTotalMemory(false) / (1024 * 1024)) + " MB managed");
    }

    private static void DarkInfo(string tag)
    {
        Vector4 d = Shader.GetGlobalVector("_ShaftDark");
        Light l = Headlamp();
        Log(F(Time.timeSinceLevelLoad) + " dark " + tag + " | _ShaftDark " + F(d.x, "0.0") + " " + F(d.y, "0.0") + " " + F(d.z, "0.00") + " " + F(d.w, "0.0") +
            " | player y " + F(motor.transform.position.y, "0.0") + " in " + LayerName(motor.transform.position + Vector3.down * 0.3f) +
            (l != null ? " | lamp " + (l.enabled ? "on" : "off") + " " + F(l.intensity, "0.0") + "/" + F(l.range, "0") + "m " + F(l.spotAngle, "0") + "/" + F(l.innerSpotAngle, "0") + " " + l.shadows : ""));
    }

    // ------------------------------------------------------------------ caves (12-02)

    private static string CaveInfo(SmoothTerrain st)
    {
        int verts = 0, chunks = 0;
        foreach (MeshFilter mf in st.GetComponentsInChildren<MeshFilter>())
            if (mf.sharedMesh != null) { verts += mf.sharedMesh.vertexCount; chunks++; }
        int[] kinds = new int[3];
        for (int i = 0; i < st.CavePathCount; i++) kinds[Mathf.Clamp(st.CavePathKind(i), 0, 2)]++;
        return "seed " + st.MatchSeed + " | " + st.CaveSummary + " | paths main " + kinds[0] + " side " + kinds[1] +
               " arena " + kinds[2] + " | gen " + F(st.GenerationMs, "0") + " ms | meshes " + chunks + " render verts " + verts;
    }

    private static void NewMapStep(string seed)
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        if (st == null) { Log("newmap: no terrain"); return; }
        st.caveSeed = int.Parse(seed);
        st.NewMap();
        Log(F(Time.timeSinceLevelLoad) + " newmap | " + CaveInfo(st));
    }

    private static void CaveDump(string tag)
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        if (st == null) return;
        StringBuilder b = new StringBuilder();
        b.Append("seed " + st.MatchSeed + "\n");
        b.Append("world " + V(st.transform.position) + " " + V(st.WorldSize) + "\n");
        b.Append("arena " + V(st.transform.TransformPoint(st.arenaCenter)) + " " + V(st.arenaRadii) + " " + (st.carveArena ? 1 : 0) + "\n");
        b.Append("surface " + F(st.transform.position.y + st.surfaceHeight) + "\n");
        foreach (RockLayer l in st.layers) b.Append("layer " + l.name + " " + F(Mathf.Min(l.topHeight, 999f)) + "\n");
        b.Append("player " + V(motor.transform.position) + "\n");
        foreach (TargetDummy td in UnityEngine.Object.FindObjectsByType<TargetDummy>(FindObjectsSortMode.None))
            b.Append("dummy " + V(td.transform.position) + "\n");
        b.Append("shape " + F(st.caveHeight) + " " + F(st.caveFlatFloor) + "\n");
        for (int i = 0; i < st.CavePathCount; i++)
        {
            Vector4[] n = st.CavePathNodes(i);
            b.Append("path " + i + " " + st.CavePathKind(i) + " " + n.Length + "\n");
            foreach (Vector4 v in n) b.Append(F(v.x, "0.00") + " " + F(v.y, "0.00") + " " + F(v.z, "0.00") + " " + F(v.w, "0.00") + "\n");
        }
        File.WriteAllText(Path.Combine(Dir, "caves_" + tag + ".txt"), b.ToString());
        Log(F(Time.timeSinceLevelLoad) + " cavedump " + tag + " | " + CaveInfo(st));
    }

    private static void CaveTp(int i, float t)
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        if (st == null || i < 0 || i >= st.CavePathCount) { Log("cavetp: no path " + i); return; }
        Vector3 fwd;
        float r;
        Vector3 p = st.CavePathPoint(i, t, out fwd, out r);
        float floorY = p.y - r * st.caveHeight * (1f - st.caveFlatFloor);
        motor.Teleport(new Vector3(p.x, floorY + 1.3f, p.z));
        Vector3 flat = Vector3.ProjectOnPlane(fwd, Vector3.up);
        if (flat.sqrMagnitude > 1e-4f) motor.transform.rotation = Quaternion.LookRotation(flat.normalized, Vector3.up);
        Log(F(Time.timeSinceLevelLoad) + " cavetp " + i + " (kind " + st.CavePathKind(i) + ") t " + F(t, "0.00") + " -> " + V(p) +
            " r " + F(r, "0.0") + " floor " + F(floorY, "0.0"));
    }

    /// <summary>Stand on the ground <paramref name="dist"/> m back from cave passage i's opening, facing it.</summary>
    private static void CaveView(int i, float dist)
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        if (st == null || i < 0 || i >= st.CavePathCount) { Log("caveview: no path " + i); return; }
        Vector4[] n = st.CavePathNodes(i);
        Vector4 far = n[Mathf.Min(n.Length - 1, 4)];
        Vector3 into = new Vector3(far.x - n[0].x, 0f, far.z - n[0].z).normalized;
        Vector3 at = new Vector3(n[0].x, n[0].y, n[0].z) - into * (dist + n[0].w);
        float y = n[0].y;
        RaycastHit hit;
        float top = st.transform.position.y + st.WorldSize.y + 5f;
        if (Physics.Raycast(new Vector3(at.x, top, at.z), Vector3.down, out hit, st.WorldSize.y + 20f)) y = hit.point.y;
        motor.Teleport(new Vector3(at.x, y + 0.2f, at.z));
        motor.transform.rotation = Quaternion.LookRotation(into, Vector3.up);
        Log(F(Time.timeSinceLevelLoad) + " caveview " + i + " -> " + V(new Vector3(at.x, y, at.z)) + " facing " + V(into));
    }

    /// <summary>The rock on its own, cut open at <paramref name="cut"/> (a height for "top", an x for "side", a z for
    /// "front") and lit from the camera without shadows. Faces turned away from the camera aren't drawn, so you see
    /// through solid rock to the floors and far walls of the caves behind the cut.</summary>
    private static void XRay(string name, string mode, float cut)
    {
        SmoothTerrain st = SmoothTerrain.Instance;
        if (st == null) return;
        Vector3 ws = st.WorldSize, o = st.transform.position;
        int w = 1600, h = mode == "top" ? 1600 : 1000;
        GameObject go = new GameObject("ClaudeXRay");
        Camera cam = go.AddComponent<Camera>();
        cam.orthographic = true;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.06f, 0.07f, 0.09f);
        cam.aspect = (float)w / h;
        if (mode == "top")
        {
            go.transform.position = new Vector3(o.x + ws.x * 0.5f, o.y + ws.y + 20f, o.z + ws.z * 0.5f);
            go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
            cam.orthographicSize = Mathf.Max(ws.x, ws.z) * 0.5f + 1f;
            cam.nearClipPlane = Mathf.Max(0.01f, ws.y + 20f - cut);
            cam.farClipPlane = ws.y + 25f;
        }
        else if (mode == "side")
        {
            go.transform.position = new Vector3(o.x - 20f, o.y + ws.y * 0.5f, o.z + ws.z * 0.5f);
            go.transform.rotation = Quaternion.LookRotation(Vector3.right, Vector3.up);
            cam.orthographicSize = ws.y * 0.5f + 1f;
            cam.nearClipPlane = 20f + cut;
            cam.farClipPlane = 20f + ws.x + 5f;
        }
        else
        {
            go.transform.position = new Vector3(o.x + ws.x * 0.5f, o.y + ws.y * 0.5f, o.z - 20f);
            go.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
            cam.orthographicSize = ws.y * 0.5f + 1f;
            cam.nearClipPlane = 20f + cut;
            cam.farClipPlane = 20f + ws.z + 5f;
        }
        GameObject lgo = new GameObject("ClaudeXRayLight");
        lgo.transform.rotation = go.transform.rotation * Quaternion.Euler(30f, 25f, 0f);
        Light li = lgo.AddComponent<Light>();
        li.type = LightType.Directional;
        li.intensity = 1.4f;
        li.shadows = LightShadows.None;
        List<KeyValuePair<Light, LightShadows>> shadowed = new List<KeyValuePair<Light, LightShadows>>();
        foreach (Light l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
            if (l != li && l.shadows != LightShadows.None)
            {
                shadowed.Add(new KeyValuePair<Light, LightShadows>(l, l.shadows));
                l.shadows = LightShadows.None;
            }
        List<Renderer> hidden = new List<Renderer>();
        foreach (Renderer r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            if (r.enabled && !r.transform.IsChildOf(st.transform)) { r.enabled = false; hidden.Add(r); }
        Vector4 dark = Shader.GetGlobalVector("_ShaftDark");
        Shader.SetGlobalVector("_ShaftDark", Vector4.zero);       // the map shows the rock lit, not dark
        RenderTexture msaa = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        msaa.antiAliasing = 4;
        RenderTexture rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        cam.targetTexture = msaa;
        cam.Render();
        cam.targetTexture = null;
        foreach (Renderer r in hidden) r.enabled = true;
        Shader.SetGlobalVector("_ShaftDark", dark);
        foreach (KeyValuePair<Light, LightShadows> kv in shadowed) kv.Key.shadows = kv.Value;
        Graphics.Blit(msaa, rt);
        RenderTexture.active = rt;
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        string file = "shot_" + shotNo.ToString("00") + "_" + name + "_xray_" + mode + ".png";
        shotNo++;
        File.WriteAllBytes(Path.Combine(Dir, file), tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        rt.Release();
        msaa.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        UnityEngine.Object.DestroyImmediate(msaa);
        UnityEngine.Object.DestroyImmediate(lgo);
        UnityEngine.Object.DestroyImmediate(go);
        Log(F(Time.timeSinceLevelLoad) + " xray " + file + " cut " + F(cut, "0.0"));
    }

    // ------------------------------------------------------------------ shots

    private static void Shot(string arg)
    {
        string name = arg, camName = "";
        int at = arg.IndexOf('@');
        if (at >= 0)
        {
            name = arg.Substring(0, at);
            camName = arg.Substring(at + 1);
        }
        int w = 960, h = 540;
        RenderTexture msaa = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        msaa.antiAliasing = 4;
        RenderTexture rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        GameObject temp = null;
        Camera cam;
        if (camName == "")
        {
            cam = tpv != null ? tpv.ActiveCamera : Camera.main;
        }
        else
        {
            temp = new GameObject("ClaudeProbeCam");
            cam = temp.AddComponent<Camera>();
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 60f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.32f, 0.34f, 0.38f);
            Light li = temp.AddComponent<Light>();
            li.type = LightType.Point;
            li.range = 10f;
            li.intensity = 2.5f;
            if (!PlaceCamera(cam, camName)) { Log("shot: bad camera " + camName); UnityEngine.Object.DestroyImmediate(temp); return; }
        }
        List<Renderer> hidden = new List<Renderer>();
        if (camName.EndsWith("!"))
            foreach (Renderer r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r.enabled && !r.transform.IsChildOf(motor.transform)) { r.enabled = false; hidden.Add(r); }
        RenderTexture keep = cam.targetTexture;
        cam.targetTexture = msaa;
        cam.Render();
        cam.targetTexture = keep;
        foreach (Renderer r in hidden) r.enabled = true;
        Graphics.Blit(msaa, rt);                       // resolves the anti-aliasing
        RenderTexture.active = rt;
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        string file = "shot_" + shotNo.ToString("00") + "_" + name + (camName != "" ? "_" + camName.Replace("!", "") : "") + ".png";
        shotNo++;
        File.WriteAllBytes(Path.Combine(Dir, file), tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        rt.Release();
        msaa.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        UnityEngine.Object.DestroyImmediate(msaa);
        if (temp != null) UnityEngine.Object.DestroyImmediate(temp);
        Log(F(Time.timeSinceLevelLoad) + " shot " + file + " | " + State());
    }

    private static bool PlaceCamera(Camera cam, string n)
    {
        int vmLayer = LayerMask.NameToLayer("Viewmodel");
        Transform t = cam.transform;
        if (n.StartsWith("vm"))
        {
            // first-person arms only, seen from beside the gun
            Camera pc = tpv != null ? tpv.ActiveCamera : Camera.main;
            Transform vmRoot = pc != null ? pc.transform.Find("Viewmodel") : null;
            if (vmRoot == null || vmLayer < 0) return false;
            Transform rh = ArmChain.Deep(vmRoot, "RightHand");
            if (rh == null) return false;
            Transform ct = pc.transform;
            Vector3 f = rh.position;
            Vector3 from = n == "vmin" ? f - ct.right * 0.28f + ct.forward * 0.1f + ct.up * 0.05f :
                           n == "vmtop" ? f + ct.up * 0.3f + ct.forward * 0.02f :
                           f + ct.right * 0.3f + ct.forward * 0.06f + ct.up * 0.06f;
            t.position = from;
            t.rotation = Quaternion.LookRotation(f + ct.forward * 0.06f - from, ct.up);
            cam.fieldOfView = 45f;
            cam.cullingMask = 1 << vmLayer;
            cam.nearClipPlane = 0.005f;
            return true;
        }
        if (body == null) return false;
        bool only = n.EndsWith("!");                   // "side!" = Digby and his guns only (no rock in the way)
        if (only) n = n.Substring(0, n.Length - 1);
        SkinnedMeshRenderer bm = BodyMesh();
        cam.cullingMask = only && bm != null ? (1 << bm.gameObject.layer) | (1 << body.gameObject.layer) :
                          vmLayer >= 0 ? ~(1 << vmLayer) : ~0;
        Transform fr = body.parent != null ? body.parent : body;
        Vector3 F0 = fr.forward, R = fr.right, U = Vector3.up;
        Transform chest = ArmChain.Deep(body, "Chest");
        Vector3 c = chest != null ? chest.position : body.position + U;
        Vector3 aim = c - U * 0.2f;
        cam.fieldOfView = 40f;
        Vector3 pos;
        switch (n)
        {
            case "side": pos = c + R * 2.3f; break;
            case "left": pos = c - R * 2.3f; break;
            case "front": pos = c + F0 * 2.4f + U * 0.1f; break;
            case "back": pos = c - F0 * 2.4f + U * 0.2f; break;
            case "q": pos = c + (F0 + R).normalized * 2.3f + U * 0.5f; break;
            case "ql": pos = c + (F0 - R).normalized * 2.3f + U * 0.5f; break;
            case "bq": pos = c + (-F0 + R).normalized * 2.3f + U * 0.4f; break;
            case "top": pos = c + U * 2.4f + F0 * 0.5f; break;
            case "low": pos = c + F0 * 1.7f + R * 0.9f - U * 0.6f; break;
            case "hand":
            case "handin":
            case "handtop":
            case "lhand":
            {
                Transform hb = ArmChain.Deep(body, n == "lhand" ? "LeftHand" : "RightHand");
                if (hb == null) return false;
                aim = hb.position;
                cam.fieldOfView = 34f;
                pos = n == "handin" ? aim - R * 0.55f + F0 * 0.45f + U * 0.15f :
                      n == "handtop" ? aim + U * 0.45f + R * 0.25f + F0 * 0.15f :
                      n == "lhand" ? aim - R * 0.5f + F0 * 0.5f + U * 0.2f :
                      aim + R * 0.55f + F0 * 0.4f + U * 0.15f;
                break;
            }
            default: return false;
        }
        t.position = pos;
        t.rotation = Quaternion.LookRotation(aim - pos, Mathf.Abs(Vector3.Dot((aim - pos).normalized, U)) > 0.95f ? F0 : U);
        return true;
    }

    // ------------------------------------------------------------------ hand poses / measuring

    private static ArmChain ArmOf(string src, string side)
    {
        object o = src == "vm" ? (object)vm : hold;
        if (o == null) return null;
        FieldInfo f = o.GetType().GetField(side == "L" ? "left" : "right", BindingFlags.NonPublic | BindingFlags.Instance);
        return f != null ? f.GetValue(o) as ArmChain : null;
    }

    private static HandPose NamedPose(string n, string src)
    {
        Vector3 z = Vector3.zero;
        switch (n)
        {
            case "rest": return new HandPose(z, z, z, z, z, 0f);
            case "open": return HandPose.Open();
            case "relaxed": return HandPose.Relaxed();
            case "grip": return HandPose.Grip();
            case "fist":
                return new HandPose(new Vector3(10, 40, 40), new Vector3(45, 65, 55), new Vector3(45, 65, 55), new Vector3(45, 65, 55),
                                    new Vector3(45, 65, 55), 25f);
            case "thumb": return new HandPose(new Vector3(0, 60, 60), z, z, z, z, 0f);
            case "thumb0": return new HandPose(new Vector3(40, 0, 0), z, z, z, z, 0f);
            case "thumbin": return new HandPose(z, z, z, z, z, 35f);
            case "index": return new HandPose(z, new Vector3(45, 65, 55), z, z, z, 0f);
            case "index0": return new HandPose(z, new Vector3(45, 0, 0), z, z, z, 0f);
            case "middle": return new HandPose(z, z, new Vector3(45, 65, 55), z, z, 0f);
            case "solved":
            {
                object o = src == "vm" ? (object)vm : hold;
                FieldInfo f = o != null ? o.GetType().GetField("rightGrip", BindingFlags.NonPublic | BindingFlags.Instance) : null;
                Dictionary<GunModel, HandPose> d = f != null ? f.GetValue(o) as Dictionary<GunModel, HandPose> : null;
                if (d != null)
                    foreach (KeyValuePair<GunModel, HandPose> kv in d)
                        if (kv.Key != null && kv.Key.name.StartsWith(loadout.CurrentGun != null ? loadout.CurrentGun.displayName : "?")) return kv.Value;
                return null;
            }
        }
        return null;
    }

    /// <summary>handshot tp|vm pose name@cam: put that pose on the right hand, hide the guns, take the shot.</summary>
    private static void HandShot(string src, string pose, string shot)
    {
        ArmChain arm = ArmOf(src, "R");
        HandPose p = NamedPose(pose, src);
        if (arm == null || p == null) { Log("handshot: no arm / pose " + src + " " + pose); return; }
        arm.SetHand(p, 1f);
        List<Renderer> off = new List<Renderer>();
        foreach (GunModel g in UnityEngine.Object.FindObjectsByType<GunModel>(FindObjectsSortMode.None))
            foreach (Renderer r in g.GetComponentsInChildren<Renderer>(true))
                if (r.enabled) { r.enabled = false; off.Add(r); }
        // this frame's skinning is already done: make the meshes skin again for this render
        List<SkinnedMeshRenderer> forced = new List<SkinnedMeshRenderer>();
        foreach (SkinnedMeshRenderer smr in UnityEngine.Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None))
            if (!smr.forceMatrixRecalculationPerRender) { smr.forceMatrixRecalculationPerRender = true; forced.Add(smr); }
        Transform pick = body != null ? ArmChain.Deep(body, "PickaxeMesh") : null;
        bool pickOn = pick != null && pick.gameObject.activeSelf;
        if (pickOn) pick.gameObject.SetActive(false);
        Shot(shot);
        foreach (SkinnedMeshRenderer smr in forced) smr.forceMatrixRecalculationPerRender = false;
        foreach (Renderer r in off) r.enabled = true;
        if (pickOn) pick.gameObject.SetActive(true);
        Log(F(Time.timeSinceLevelLoad) + " handshot " + src + " " + pose + " T(" + V(p.curl[0]) + ") I(" + V(p.curl[1]) + ") in " + F(p.thumbIn, "0"));
    }

    /// <summary>jointshot tp|vm pose name@cam: the fingers of that pose drawn as coloured balls the size of the
    /// finger (thumb yellow, index red, middle green, ring blue, little magenta), his body hidden, the gun showing.</summary>
    private static void JointShot(string src, string pose, string shot)
    {
        ArmChain arm = ArmOf(src, "R");
        HandPose p = NamedPose(pose, src);
        if (arm == null || p == null) { Log("jointshot: no arm / pose"); return; }
        arm.SetHand(p, 1f);
        float r = GripSolver.FingerRadius * arm.hand.lossyScale.x;
        int layer = src == "vm" ? LayerMask.NameToLayer("Viewmodel") : body.gameObject.layer;
        Color[] cols = { Color.yellow, Color.red, Color.green, new Color(0.2f, 0.4f, 1f), Color.magenta };
        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        List<GameObject> balls = new List<GameObject>();
        for (int d = 0; d < 5; d++)
        {
            if (!arm.HasDigit(d)) continue;
            Material mat = new Material(sh);
            mat.SetColor("_BaseColor", cols[d]);
            for (int k = 0; k < 3; k++)
                for (int q = 0; q < 3; q++)
                {
                    GameObject g = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    UnityEngine.Object.DestroyImmediate(g.GetComponent<Collider>());
                    g.layer = layer;
                    g.transform.position = Vector3.Lerp(arm.Joint(d, k), arm.Joint(d, k + 1), q / 3f);
                    g.transform.localScale = Vector3.one * 2f * r * (1f - 0.08f * k) * (q == 0 ? 1.05f : 0.95f);
                    g.GetComponent<Renderer>().sharedMaterial = mat;
                    balls.Add(g);
                }
        }
        // the hand bone and the grip bone as small white balls
        Material white = new Material(sh);
        white.SetColor("_BaseColor", Color.white);
        foreach (Transform t in new[] { arm.hand, arm.grip })
        {
            if (t == null) continue;
            GameObject g = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            UnityEngine.Object.DestroyImmediate(g.GetComponent<Collider>());
            g.layer = layer;
            g.transform.position = t.position;
            g.transform.localScale = Vector3.one * r;
            g.GetComponent<Renderer>().sharedMaterial = white;
            balls.Add(g);
        }
        List<Renderer> off = new List<Renderer>();
        foreach (SkinnedMeshRenderer smr in UnityEngine.Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None))
            if (smr.enabled) { smr.enabled = false; off.Add(smr); }
        Shot(shot);
        foreach (Renderer rr in off) rr.enabled = true;
        foreach (GameObject g in balls) UnityEngine.Object.DestroyImmediate(g);
        Log(F(Time.timeSinceLevelLoad) + " jointshot " + src + " " + pose);
    }

    /// <summary>Where the fingers are against the gun: clearance of every finger segment (cm, - = inside) for a few
    /// poses, and the index finger against the trigger, in the hand bone's own axes.</summary>
    private static void GripDebug(string tag, string src)
    {
        ArmChain arm = ArmOf(src, "R");
        GunModel m = null;
        if (src == "vm")
        {
            FieldInfo f = typeof(GunViewmodel).GetField("shown", BindingFlags.NonPublic | BindingFlags.Instance);
            m = f != null ? f.GetValue(vm) as GunModel : null;
        }
        else if (hold != null) m = hold.InHand;
        if (arm == null || m == null) { Log("gripdebug: no arm / gun"); return; }
        float sc = arm.hand.lossyScale.x;
        List<Vector3> tris = GripSolver.TrianglesNear(m, m.grip.position, 0.24f * sc);
        float r = GripSolver.FingerRadius * sc;
        GripSolver.Surface surf = new GripSolver.Surface(tris);
        StringBuilder b = new StringBuilder();
        b.Append(F(Time.timeSinceLevelLoad) + " gripdebug " + tag + " " + src + " | gun " + m.name + " tris " + tris.Count / 3 + " r " + F(r * 100f, "0.0") + "cm (press = how deep each segment is in the gun, cm)" +
                 " readable " + (m.GetComponentInChildren<MeshFilter>() != null && m.GetComponentInChildren<MeshFilter>().sharedMesh.isReadable));
        Vector3 z = Vector3.zero;
        HandPose[] poses = { HandPose.WideOpen(), HandPose.Open(), new HandPose(z, z, z, z, z, 0f), HandPose.Grip() };
        string[] names = { "wide", "open", "rest", "grip" };
        for (int i = 0; i < poses.Length; i++)
        {
            arm.SetHand(poses[i], 1f);
            b.Append("\n   " + names[i] + ":");
            for (int d = 0; d < 5; d++)
            {
                b.Append(" " + "TIMRP"[d] + "(");
                for (int k = 0; k < 3; k++)
                    b.Append((k > 0 ? "," : "") + F(surf.Press(arm.Joint(d, k), arm.Joint(d, k + 1), r * (1f - 0.08f * k)) * 100f, "0.0"));
                b.Append(")");
            }
        }
        // the index finger and the trigger, in the hand's axes (cm)
        arm.SetHand(new HandPose(z, z, z, z, z, 0f), 1f);
        Vector3 tp = GripSolver.TriggerPoint(m);
        Transform h = arm.hand;
        b.Append("\n   trigger (hand axes, cm) " + V(h.InverseTransformPoint(tp) * sc * 100f) + "  grip marker " + V(h.InverseTransformPoint(m.grip.position) * sc * 100f) +
                 (arm.grip != null ? "  grip bone " + V(h.InverseTransformPoint(arm.grip.position) * sc * 100f) : ""));
        for (int k = 0; k <= 3; k++)
            b.Append("\n   index J" + k + " " + V(h.InverseTransformPoint(arm.Joint(1, k)) * sc * 100f) + "  to trigger " + F(Vector3.Distance(arm.Joint(1, k), tp) * 100f, "0.0") + "cm");
        b.Append("\n   trigger marker " + (m.trigger != null ? V(h.InverseTransformPoint(m.trigger.position) * sc * 100f) : "none") +
                 "  gun grip axes in hand: fwd " + V(h.InverseTransformDirection(m.grip.forward)) + " up " + V(h.InverseTransformDirection(m.grip.up)));
        Log(b.ToString());
    }

    /// <summary>His shape: the front of his body per height and side, shoulders, arm lengths (metres, his frame).</summary>
    private static void Measure(string tag)
    {
        SkinnedMeshRenderer smr = BodyMesh();
        Transform hips = ArmChain.Deep(body, "Hips");
        if (smr == null || hips == null) return;
        Transform fr = body.parent != null ? body.parent : body;
        Vector3 F0 = fr.forward, R = fr.right;
        Mesh baked = new Mesh();
        smr.BakeMesh(baked);
        Vector3[] v = baked.vertices;
        BoneWeight[] bw = smr.sharedMesh.boneWeights;
        Transform[] bones = smr.bones;
        Matrix4x4 m = smr.transform.localToWorldMatrix;
        // same check as Clip(): which matrix puts the hand vertices on the hand
        Matrix4x4 m2 = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
        int hb = -1;
        for (int i = 0; i < bones.Length; i++) if (bones[i] != null && (bones[i].name == "RightHand" || bones[i].name == "FP_RightHand")) hb = i;
        if (hb >= 0)
        {
            Vector3 c1 = Vector3.zero, c2 = Vector3.zero;
            int cnt = 0;
            for (int i = 0; i < v.Length; i++)
                if (bw[i].boneIndex0 == hb && bw[i].weight0 > 0.9f) { c1 += m.MultiplyPoint3x4(v[i]); c2 += m2.MultiplyPoint3x4(v[i]); cnt++; }
            if (cnt > 0 && (c2 / cnt - bones[hb].position).sqrMagnitude < (c1 / cnt - bones[hb].position).sqrMagnitude) m = m2;
        }
        // front-most torso point per height band (5 cm) and side band (10 cm)
        int H = 26, S = 9;
        float[,] front = new float[H, S];
        for (int a = 0; a < H; a++) for (int b = 0; b < S; b++) front[a, b] = float.NaN;
        for (int i = 0; i < v.Length; i++)
        {
            Transform bn = bones[bw[i].boneIndex0];
            if (bn == null || Category(bn.name) != 100) continue;
            Vector3 d = m.MultiplyPoint3x4(v[i]) - hips.position;
            int a = Mathf.FloorToInt((d.y + 0.4f) / 0.05f), b = Mathf.FloorToInt((Vector3.Dot(d, R) + 0.45f) / 0.1f);
            if (a < 0 || a >= H || b < 0 || b >= S) continue;
            float f = Vector3.Dot(d, F0);
            if (float.IsNaN(front[a, b]) || f > front[a, b]) front[a, b] = f;
        }
        UnityEngine.Object.DestroyImmediate(baked);
        StringBuilder sb = new StringBuilder();
        sb.Append(F(Time.timeSinceLevelLoad) + " measure " + tag + " (front of torso from hips, metres; rows = height above hips, cols = right -0.4..0.4)\n");
        for (int a = H - 1; a >= 0; a--)
        {
            sb.Append("   up " + F(-0.4f + a * 0.05f + 0.025f, "+0.00;-0.00") + ":");
            for (int b = 0; b < S; b++) sb.Append(float.IsNaN(front[a, b]) ? "     ." : " " + F(front[a, b], "+0.00;-0.00"));
            sb.Append("\n");
        }
        foreach (string side in new[] { "Right", "Left" })
        {
            Transform u = ArmChain.Deep(body, side + "UpperArm"), l = ArmChain.Deep(body, side + "LowerArm"), h = ArmChain.Deep(body, side + "Hand");
            Transform g = ArmChain.Deep(body, side == "Right" ? "Pickaxe" : "LeftGrip");
            if (u == null || l == null || h == null) continue;
            Vector3 d = u.position - hips.position;
            sb.Append("   " + side + " shoulder (R,U,F) " + V(new Vector3(Vector3.Dot(d, R), d.y, Vector3.Dot(d, F0))) +
                      " upper " + F(Vector3.Distance(u.position, l.position)) + " fore " + F(Vector3.Distance(l.position, h.position)) +
                      (g != null ? " hand->grip " + F(Vector3.Distance(h.position, g.position)) : "") + "\n");
        }
        Log(sb.ToString().TrimEnd());
    }

    // ------------------------------------------------------------------ clipping

    private static readonly string[] Cats = { "R.up", "R.fore", "R.hand", "L.up", "L.fore", "L.hand", "gun.torso", "gun.legs" };

    private static int Category(string bone)
    {
        if (bone.StartsWith("FP_")) bone = bone.Substring(3);
        bool r = bone.StartsWith("Right") || bone.EndsWith(".R");
        bool l = bone.StartsWith("Left") || bone.EndsWith(".L");
        int side = r ? 0 : l ? 3 : -1;
        if (bone.Contains("Leg") || bone.Contains("Foot") || bone.Contains("Toe") || bone.Contains("Knee")) return 101;    // legs
        if (bone.Contains("Shoulder") || bone == "Pickaxe" || bone == "LeftGrip") return -1;                              // ignore
        if (side >= 0)
        {
            if (bone.Contains("UpperArm")) return side;
            if (bone.Contains("LowerArm") || bone.Contains("Elbow")) return side + 1;
            if (bone.Contains("Hand") || bone.Contains("Thumb") || bone.Contains("Index") || bone.Contains("Middle") ||
                bone.Contains("Ring") || bone.Contains("Pinky")) return side + 2;
        }
        return 100;                                                                                                         // torso
    }

    private static SkinnedMeshRenderer BodyMesh()
    {
        SkinnedMeshRenderer best = null;
        if (body == null) return null;
        foreach (SkinnedMeshRenderer s in body.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (s.sharedMesh != null && (best == null || s.bones.Length > best.bones.Length)) best = s;
        return best;
    }

    private class Grid
    {
        public readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>();
        public Vector3[] p, n;
        public float size = 0.08f;

        public static long CellKey(int x, int y, int z) { return ((long)(x + 100000) << 40) ^ ((long)(y + 100000) << 20) ^ (long)(z + 100000); }

        public void Add(int i)
        {
            Vector3 q = p[i] / size;
            long k = CellKey(Mathf.FloorToInt(q.x), Mathf.FloorToInt(q.y), Mathf.FloorToInt(q.z));
            List<int> l;
            if (!cells.TryGetValue(k, out l)) cells[k] = l = new List<int>();
            l.Add(i);
        }

        /// <summary>Depth of point a inside the surface (0 if outside or no surface near).</summary>
        public float Inside(Vector3 a)
        {
            Vector3 q = a / size;
            int x = Mathf.FloorToInt(q.x), y = Mathf.FloorToInt(q.y), z = Mathf.FloorToInt(q.z);
            float best = float.MaxValue;
            int bi = -1;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        List<int> l;
                        if (!cells.TryGetValue(CellKey(x + dx, y + dy, z + dz), out l)) continue;
                        foreach (int i in l)
                        {
                            float d = (p[i] - a).sqrMagnitude;
                            if (d < best) { best = d; bi = i; }
                        }
                    }
            if (bi < 0 || best > size * size) return 0f;
            float depth = -Vector3.Dot(a - p[bi], n[bi]);
            return depth > 0.004f ? depth : 0f;
        }
    }

    private static readonly Vector3[] worstAt = new Vector3[8];     // deepest vertex per category, from his hips (R,U,F)

    private static Vector3 FromHips(Vector3 p)
    {
        Transform hips = ArmChain.Deep(body, "Hips");
        Vector3 d = p - (hips != null ? hips.position : body.position);
        return new Vector3(Vector3.Dot(d, body.right), d.y, Vector3.Dot(d, body.forward));
    }

    private static Vector2[] Clip()
    {
        Vector2[] res = new Vector2[Cats.Length];
        SkinnedMeshRenderer smr = BodyMesh();
        if (smr == null) return res;
        Mesh baked = new Mesh();
        smr.BakeMesh(baked);
        Vector3[] v = baked.vertices, nr = baked.normals;
        Mesh src = smr.sharedMesh;
        BoneWeight[] bw = src.boneWeights;
        Transform[] bones = smr.bones;
        // which way round does BakeMesh want its matrix? Pick the one that puts the right hand's vertices on the hand.
        Matrix4x4 m1 = smr.transform.localToWorldMatrix;
        Matrix4x4 m2 = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
        int[] cat = new int[bones.Length];
        int handBone = -1;
        for (int i = 0; i < bones.Length; i++)
        {
            cat[i] = bones[i] != null ? Category(bones[i].name) : -1;
            if (bones[i] != null && (bones[i].name == "RightHand" || bones[i].name == "FP_RightHand")) handBone = i;
        }
        Matrix4x4 m = m1;
        if (handBone >= 0)
        {
            Vector3 c1 = Vector3.zero, c2 = Vector3.zero;
            int cnt = 0;
            for (int i = 0; i < v.Length; i++)
                if (bw[i].boneIndex0 == handBone && bw[i].weight0 > 0.9f) { c1 += m1.MultiplyPoint3x4(v[i]); c2 += m2.MultiplyPoint3x4(v[i]); cnt++; }
            if (cnt > 0)
            {
                Vector3 hp = bones[handBone].position;
                m = (c1 / cnt - hp).sqrMagnitude <= (c2 / cnt - hp).sqrMagnitude ? m1 : m2;
            }
        }
        Vector3[] wp = new Vector3[v.Length], wn = new Vector3[v.Length];
        for (int i = 0; i < v.Length; i++)
        {
            wp[i] = m.MultiplyPoint3x4(v[i]);
            wn[i] = m.MultiplyVector(nr[i]).normalized;
        }
        Grid torso = new Grid { p = wp, n = wn }, legs = new Grid { p = wp, n = wn };
        int[] vc = new int[v.Length];
        for (int i = 0; i < v.Length; i++)
        {
            int c = cat[bw[i].boneIndex0];
            vc[i] = c;
            if (c == 100) torso.Add(i);
            else if (c == 101) legs.Add(i);
        }
        Transform ru = ArmChain.Deep(body, "RightUpperArm"), rl = ArmChain.Deep(body, "RightLowerArm");
        Transform lu = ArmChain.Deep(body, "LeftUpperArm"), ll = ArmChain.Deep(body, "LeftLowerArm");
        for (int i = 0; i < v.Length; i++)
        {
            int c = vc[i];
            if (c < 0 || c > 5) continue;
            if (c == 0 || c == 3)
            {
                // the top of the upper arm always sits in the shoulder: only count its lower half
                Transform a = c == 0 ? ru : lu, b = c == 0 ? rl : ll;
                if (a != null && b != null)
                {
                    Vector3 ab = b.position - a.position;
                    if (Vector3.Dot(wp[i] - a.position, ab) < 0.5f * ab.sqrMagnitude) continue;
                }
            }
            float d = torso.Inside(wp[i]);
            if (d > 0.01f) res[c].x += 1;
            if (d > res[c].y) { res[c].y = d; worstAt[c] = FromHips(wp[i]); }
        }
        UnityEngine.Object.DestroyImmediate(baked);
        if (hold != null && hold.InHand != null)
        {
            foreach (MeshFilter mf in hold.InHand.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.name.Contains("Flash") || mf.sharedMesh == null) continue;
                Renderer rr = mf.GetComponent<Renderer>();
                if (rr != null && !rr.enabled) continue;
                Matrix4x4 gm = mf.transform.localToWorldMatrix;
                foreach (Vector3 p in mf.sharedMesh.vertices)
                {
                    Vector3 q = gm.MultiplyPoint3x4(p);
                    float d = torso.Inside(q);
                    if (d > 0.01f) res[6].x += 1;
                    if (d > res[6].y) { res[6].y = d; worstAt[6] = FromHips(q); }
                    d = legs.Inside(q);
                    if (d > 0.01f) res[7].x += 1;
                    if (d > res[7].y) { res[7].y = d; worstAt[7] = FromHips(q); }
                }
            }
        }
        return res;
    }

    private static string ClipText(Vector2[] r)
    {
        StringBuilder b = new StringBuilder();
        for (int i = 0; i < Cats.Length; i++)
            b.Append(Cats[i] + " " + (int)r[i].x + "/" + F(r[i].y * 100f, "0.0") + "cm" +
                     (r[i].y > 0.015f ? " at(R,U,F) " + V(worstAt[i]) : "") + "  ");
        return b.ToString();
    }

    private static void Track()
    {
        trackTicks++;
        Vector2[] r = Clip();
        for (int i = 0; i < Cats.Length; i++)
        {
            Vector2 cur;
            if (!trackMax.TryGetValue(Cats[i], out cur)) { cur = Vector2.zero; trackWorstAt[Cats[i]] = 0f; }
            if (r[i].y > cur.y) { trackWorstAt[Cats[i]] = Time.timeSinceLevelLoad; trackWorstPos[Cats[i]] = worstAt[i]; }
            trackMax[Cats[i]] = new Vector2(Mathf.Max(cur.x, r[i].x), Mathf.Max(cur.y, r[i].y));
        }
    }
}
