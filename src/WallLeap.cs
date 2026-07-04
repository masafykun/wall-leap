using System.Collections.Generic;
using UnityEngine;

// WALL LEAP — a wall-kick CHIMNEY climber. You are a nimble neon climber pinned to one of two
// vertical neon walls, sliding slowly downward. Your ONE input (tap / click / Space / touch) =
// LEAP: kick off the wall and ricochet in a clean arc to the OPPOSITE wall, gaining height. Ping-
// pong upward forever while a rising VOID devours the shaft below you and spiked patches slide DOWN
// the walls toward you. Distinct from the studio's other two climbers: sky-hopper is auto-bounce
// STEERING on static platforms; crumble-tower is RUN + manual jump on collapsing floors. WALL LEAP
// is a RHYTHM wall-kick — you don't steer, you TIME each kick.
//
// Studio identity (built fresh, not a clone):
//   * APEX PERFECT: each wall gives you a brief LEAP WINDOW (the climber's core glows gold when it's
//     open). Kick inside the window = PERFECT (a tall, fast leap). Kick too early or too late = a
//     weak scramble that barely climbs. The window teaches itself: the core dims->golds->reddens.
//   * KICK CHAIN: consecutive PERFECTs climb a rising pentatonic scale and build a score multiplier.
//   * FEVER SURGE: a chain of 5 PERFECTs ignites FEVER = score x2 + taller leaps + golden bloom +
//     widened view; any off-window kick snuffs it.
//   * THE RISING VOID: the shaft floods from below and accelerates with altitude. Perfect rhythm
//     outclimbs it; sloppy timing gets swallowed. HEIGHT is the score, "one more" is your own best.
//
// Accessibility: the opening void sits far below (a calm intro); every kick still gains SOME height
// so a beginner survives while learning the window; lethal only when the void actually engulfs you
// or you grab a spiked patch; the first manual tap takes control with a fresh gentle run.
//
// 100% code-generated for reliable WebGL with engine-code stripping disabled: NO Rigidbody / NO
// colliders. The leap is a SCRIPTED sinusoidal hop (fully deterministic -> predictable, autopilot-
// friendly), every hit test is arithmetic. Juice supplies strip-safe FX/BGM. The default scene
// camera/light are stripped and rebuilt so we never double-light or shoot the wrong camera.
public class WallLeap : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__WallLeap");
        go.AddComponent<WallLeap>();
        DontDestroyOnLoad(go);
    }

    // ---- shaft geometry ----
    const float WALLX = 2.35f;   // x of the climber's CENTER when clung to a wall (+ = right, - = left)
    const float RR    = 0.42f;   // climber radius for band overlap tests
    const float WALL_HALF = 300f;

    // ---- leap / slide tuning ----
    const float AIR          = 0.40f;   // seconds of flight per kick (constant -> predictable arc)
    const float GAIN_PERFECT = 3.6f;    // structural height gained by a PERFECT kick
    const float GAIN_OFF     = 1.55f;   // height gained by a mistimed (early/late) kick
    const float FEVER_BONUS  = 0.9f;    // extra height per kick while FEVER is lit
    const float SLIDE        = 1.55f;   // downward wall-slide speed while clung
    const float PERFECT_LO   = 0.135f;  // window opens this long after attaching
    const float PERFECT_HI   = 0.34f;   // window closes here (kick after = LATE)
    const int   FEVER_NEED    = 5;      // perfect chain to ignite FEVER

    // ---- rising void ----
    const float VOID_START = -16f;      // initial void top (far below the y=0 start)
    const float VOID_MIN   = 2.3f;      // void rise speed at ground
    const float VOID_MAX   = 6.4f;      // void rise speed at high altitude
    const float VOID_RAMP  = 250f;      // altitude over which the void ramps to max
    const float DANGER_GAP = 7.5f;      // vertical gap under which the danger vignette kicks in

    // ---- hazards / orbs ----
    const float HAZ_START_Y = 65f;      // altitude before spiked patches begin
    const float HAZ_HALF    = 1.35f;    // half height of a spiked patch band
    const float HAZ_VY      = 1.4f;     // patch descent speed

    const float SCORE_PER_UNIT = 6f;

    enum State { Climb, Over }
    State state = State.Climb;

    // -------------------------------------------------------------- entities
    class Rung { public Transform tr; public int side; }
    class Hazard { public Transform tr; public Material glow; public int side; public float y; public bool live; }
    class Orb { public Transform tr; public Material mat; public float y; public float x; public bool live; }
    class Ghost { public Transform tr; public Material mat; public float life; }

    readonly List<Rung>   rungs   = new List<Rung>();
    readonly List<Hazard> hazards = new List<Hazard>();
    readonly List<Orb>    orbs    = new List<Orb>();
    readonly List<Ghost>  ghosts  = new List<Ghost>();

    // -------------------------------------------------------------- scene refs
    Transform cam; Camera camComp;
    Transform lWall, rWall; Material lWallMat, rWallMat;
    Transform climber, body, core; Material bodyMat, coreMat;
    Transform voidRoot; Material voidTopMat;
    Light sun;
    TextMesh hudScore, hudBest, comboText, banner, dbg, hint;
    Transform chargeFill, chargeBack, dangerTint, feverTint;
    Material chargeMat;

    // -------------------------------------------------------------- run state
    int   side = -1;              // wall the climber is clung to (-1 left, +1 right)
    bool  attached = true;
    float px, py;                 // structural position (py = true climb height, no visual bump)
    float slideTimer;             // time clung to the current wall
    float hopT, hopFromY, hopGain, hopArc; int hopSide; bool hopPerfect;

    float maxY, runTime;
    int   score, best, comboC, longestChain;
    bool  fever; float feverFlash;
    float voidY, voidSpeed;
    int   perfects, offs, orbGrab;

    // input
    bool ptrDown, ptrWasDown, tapQueued;
    bool attract = true; float attractCd;

    // camera / hud
    float camY, camVel2; Vector3 camVel; float shakeT;
    float halfH = 5f, halfW = 8f, hudScale = 1f;
    const float HUD_Z = 7f, FOV = 58f;
    bool showDbg; float fps, bannerTimer, overTimer;
    string lastGrade = "-";

    // spawn cursors
    float nextHazY, nextOrbY;

    // ================================================================ boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            if (mr.gameObject.name == "Cube" || mr.gameObject.name == "Sphere") Destroy(mr.gameObject);

        best = PlayerPrefs.GetInt("wallleap_best", 0);

        BuildEnvironment();
        BuildCamera();
        BuildShaft();
        BuildClimber();
        BuildVoid();
        BuildHud();
        ResetRun(true);
    }

    // ================================================================ materials
    static Material Mat(Color c, float metallic, float smooth, float emi)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emi > 0f && m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * emi);
        }
        return m;
    }

    // Full-bright unlit (Sprites/Default is always present in the WebGL build; URP/Unlit is stripped).
    static Material MatUnlit(Color c)
    {
        var sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(sh) { color = c };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        return m;
    }

    static void NoCollide(GameObject g) { var c = g.GetComponent<Collider>(); if (c) Destroy(c); }

    // ================================================================ environment
    void BuildEnvironment()
    {
        sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(0.85f, 0.9f, 1f);
        sun.intensity = 1.05f;
        sun.transform.rotation = Quaternion.Euler(38f, 26f, 0f);
        sun.shadows = LightShadows.None;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.26f, 0.30f, 0.52f);
        RenderSettings.ambientEquatorColor = new Color(0.14f, 0.15f, 0.32f);
        RenderSettings.ambientGroundColor  = new Color(0.05f, 0.05f, 0.13f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.05f, 0.05f, 0.13f);
        RenderSettings.fogStartDistance = 20f;
        RenderSettings.fogEndDistance = 95f;
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera");
        cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = new Color(0.04f, 0.04f, 0.11f);
        camComp.fieldOfView = FOV;
        camComp.farClipPlane = 260f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
        cam.position = new Vector3(0f, 2f, -CamDist());
        cam.LookAt(new Vector3(0f, 4f, 0f));
    }

    // ================================================================ shaft
    void BuildShaft()
    {
        lWall = BuildWall(-1, new Color(0.08f, 0.55f, 0.72f), out lWallMat);
        rWall = BuildWall(+1, new Color(0.62f, 0.12f, 0.5f), out rWallMat);

        // scrolling wall rungs for a sense of vertical speed
        for (int i = 0; i < 30; i++)
        {
            int sd = (i % 2 == 0) ? -1 : 1;
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(g); g.name = "Rung";
            g.transform.localScale = new Vector3(0.5f, 0.14f, 1.4f);
            var col = sd < 0 ? new Color(0.15f, 0.8f, 1f) : new Color(1f, 0.3f, 0.85f);
            g.GetComponent<Renderer>().sharedMaterial = MatUnlit(col * 0.85f);
            rungs.Add(new Rung { tr = g.transform, side = sd });
        }

        // faint receding back pillars for depth parallax
        for (int i = 0; i < 8; i++)
        {
            var p = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(p); p.name = "Pillar";
            float xx = (i % 2 == 0 ? -1f : 1f) * (5.5f + (i / 2) * 1.6f);
            p.transform.localScale = new Vector3(0.5f, WALL_HALF * 2f, 0.5f);
            p.transform.position = new Vector3(xx, 0f, 9f + (i / 2) * 4f);
            p.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.09f, 0.10f, 0.2f), 0.1f, 0.3f, 0.06f);
        }
    }

    Transform BuildWall(int sd, Color glow, out Material rimMat)
    {
        var root = new GameObject(sd < 0 ? "LeftWall" : "RightWall").transform;

        var slab = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(slab);
        slab.transform.SetParent(root, false);
        slab.transform.localScale = new Vector3(0.6f, WALL_HALF * 2f, 5.5f);
        slab.transform.localPosition = new Vector3(sd * (WALLX + 0.6f), 0f, 1.6f);
        slab.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.10f, 0.10f, 0.18f), 0.2f, 0.35f, 0f);

        // inner emissive rim facing the shaft
        var rim = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(rim);
        rim.transform.SetParent(root, false);
        rim.transform.localScale = new Vector3(0.14f, WALL_HALF * 2f, 0.7f);
        rim.transform.localPosition = new Vector3(sd * (WALLX + 0.28f), 0f, -0.4f);
        rimMat = MatUnlit(glow);
        rim.GetComponent<Renderer>().sharedMaterial = rimMat;

        return root;
    }

    void LayoutRungs()
    {
        float span = 60f, step = span / (rungs.Count * 0.5f);
        int li = 0, ri = 0;
        float baseY = camY - 24f;
        foreach (var r in rungs)
        {
            int idx = r.side < 0 ? li++ : ri++;
            float y = baseY + Mathf.Repeat(idx * step * 2f - maxY * 0.6f + (r.side < 0 ? 0f : step), span);
            r.tr.position = new Vector3(r.side * (WALLX + 0.2f), y, -0.4f);
        }
    }

    // ================================================================ climber
    void BuildClimber()
    {
        climber = new GameObject("Climber").transform;
        body = new GameObject("Body").transform; body.SetParent(climber, false);

        bodyMat = Mat(new Color(0.95f, 0.97f, 1f), 0.35f, 0.55f, 0.12f);
        var shell = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(shell);
        shell.transform.SetParent(body, false);
        shell.transform.localScale = new Vector3(0.72f, 0.86f, 0.72f);
        shell.GetComponent<Renderer>().sharedMaterial = bodyMat;

        // glowing timing core (the LEAP-WINDOW readout: dim -> gold -> red)
        var c = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(c);
        c.transform.SetParent(body, false);
        c.transform.localScale = Vector3.one * 0.5f;
        c.transform.localPosition = new Vector3(0f, 0f, -0.16f);
        coreMat = MatUnlit(new Color(0.3f, 0.8f, 1f));
        c.GetComponent<Renderer>().sharedMaterial = coreMat;
        core = c.transform;

        // two reaching "hands" that grip the current wall
        for (int s = -1; s <= 1; s += 2)
        {
            var h = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(h);
            h.transform.SetParent(body, false);
            h.transform.localScale = new Vector3(0.42f, 0.22f, 0.22f);
            h.transform.localPosition = new Vector3(0.38f * s, 0.28f * s, 0f);
            h.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.55f, 0.62f, 0.78f), 0.4f, 0.5f, 0.05f);
        }
    }

    // ================================================================ void
    void BuildVoid()
    {
        voidRoot = new GameObject("Void").transform;

        var body = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(body);
        body.transform.SetParent(voidRoot, false);
        body.transform.localScale = new Vector3(14f, 40f, 8f);
        body.transform.localPosition = new Vector3(0f, -20f, 1.5f);
        body.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.18f, 0.03f, 0.02f), 0.1f, 0.2f, 0.1f);

        // molten jagged top edge
        for (int i = 0; i < 11; i++)
        {
            var tooth = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(tooth);
            tooth.transform.SetParent(voidRoot, false);
            float x = -6f + i * 1.2f;
            float h = 0.5f + (i % 3) * 0.55f;
            tooth.transform.localScale = new Vector3(1.15f, h, 1.2f);
            tooth.transform.localPosition = new Vector3(x, h * 0.5f, 0.2f);
            var m = MatUnlit(new Color(1f, 0.45f + (i % 2) * 0.1f, 0.12f));
            if (i == 0) voidTopMat = m;
            tooth.GetComponent<Renderer>().sharedMaterial = m;
        }
        // glowing lip strip
        var lip = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(lip);
        lip.transform.SetParent(voidRoot, false);
        lip.transform.localScale = new Vector3(14f, 0.18f, 1.4f);
        lip.transform.localPosition = new Vector3(0f, 0f, 0.1f);
        lip.GetComponent<Renderer>().sharedMaterial = MatUnlit(new Color(1f, 0.75f, 0.25f));
    }

    // ================================================================ HUD
    TextMesh MakeText(float size, Color c, TextAnchor anchor, TextAlignment align)
    {
        var t = new GameObject("T").AddComponent<TextMesh>();
        t.fontSize = 96; t.characterSize = size; t.color = c; t.anchor = anchor; t.alignment = align;
        t.transform.SetParent(cam, false);
        t.transform.localRotation = Quaternion.identity;
        return t;
    }

    Transform MakeBar(Color c, out Material mat)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(q); q.name = "Bar";
        mat = MatUnlit(c);
        q.GetComponent<Renderer>().sharedMaterial = mat;
        q.transform.SetParent(cam, false);
        q.transform.localRotation = Quaternion.identity;
        return q.transform;
    }

    void BuildHud()
    {
        Material dt;
        dangerTint = MakeBar(new Color(0.8f, 0.05f, 0.05f, 0f), out dt);
        dangerTint.localPosition = new Vector3(0f, 0f, HUD_Z + 1.6f);
        dangerTint.localScale = new Vector3(120f, 80f, 1f);

        Material ft;
        feverTint = MakeBar(new Color(1f, 0.72f, 0.2f, 0f), out ft);
        feverTint.localPosition = new Vector3(0f, 0f, HUD_Z + 1.5f);
        feverTint.localScale = new Vector3(120f, 80f, 1f);

        Material cb;
        chargeBack = MakeBar(new Color(0.13f, 0.15f, 0.27f, 0.85f), out cb);
        chargeFill = MakeBar(new Color(1f, 0.82f, 0.28f, 1f), out chargeMat);

        hudScore = MakeText(0.085f, Color.white, TextAnchor.UpperLeft, TextAlignment.Left);
        hudBest  = MakeText(0.060f, new Color(0.9f, 0.95f, 1f), TextAnchor.UpperRight, TextAlignment.Right);
        comboText= MakeText(0.13f, new Color(1f, 0.9f, 0.4f), TextAnchor.MiddleCenter, TextAlignment.Center);
        banner   = MakeText(0.12f, Color.white, TextAnchor.MiddleCenter, TextAlignment.Center);
        hint     = MakeText(0.055f, new Color(0.85f, 0.95f, 1f), TextAnchor.MiddleCenter, TextAlignment.Center);
        dbg      = MakeText(0.040f, new Color(0.7f, 1f, 0.75f), TextAnchor.LowerLeft, TextAlignment.Left);
        dbg.gameObject.SetActive(false);

        comboText.text = ""; banner.text = "";
        AdjustHud();
    }

    void AdjustHud()
    {
        if (camComp == null) return;
        float aspect = Mathf.Max(0.35f, camComp.aspect);
        halfH = HUD_Z * Mathf.Tan(camComp.fieldOfView * 0.5f * Mathf.Deg2Rad);
        halfW = halfH * aspect;
        const float REF = 7.4f;
        hudScale = Mathf.Clamp(halfW / REF, 0.42f, 1.2f);
        bool portrait = aspect < 0.95f;
        float ix = halfW * (portrait ? 0.96f : 0.93f), topY = halfH * 0.82f;

        hudScore.transform.localPosition = new Vector3(-ix, topY, HUD_Z); hudScore.characterSize = (portrait ? 0.05f : 0.072f) * hudScale;
        hudBest.transform.localPosition  = new Vector3( ix, topY, HUD_Z); hudBest.characterSize  = (portrait ? 0.044f : 0.054f) * hudScale;

        // charge (fever progress) bar: thin full-width strip at the very top edge, above the header text
        float barW = halfW * 1.94f, barH = halfH * 0.04f, barY = halfH * 0.95f;
        chargeBack.localPosition = new Vector3(0f, barY, HUD_Z); chargeBack.localScale = new Vector3(barW, barH, 1f);
        UpdateChargeBar(barW, barH, barY);

        dbg.transform.localPosition       = new Vector3(-ix, -halfH * 0.28f, HUD_Z); dbg.characterSize = 0.04f * hudScale;
        comboText.transform.localPosition = new Vector3(0f, -halfH * 0.44f, HUD_Z);
        float bannerY = (state == State.Over) ? halfH * 0.06f : halfH * 0.42f;
        banner.transform.localPosition    = new Vector3(0f, bannerY, HUD_Z); banner.characterSize = (portrait ? 0.088f : 0.115f) * hudScale;
        hint.transform.localPosition       = new Vector3(0f, -halfH * 0.66f, HUD_Z); hint.characterSize = (portrait ? 0.042f : 0.055f) * hudScale;
    }

    void UpdateChargeBar(float barW, float barH, float barY)
    {
        float f = fever ? 1f : Mathf.Clamp01((float)comboC / FEVER_NEED);
        chargeFill.localScale = new Vector3(barW * f, barH * 0.72f, 1f);
        chargeFill.localPosition = new Vector3(-barW * 0.5f + barW * f * 0.5f, barY, HUD_Z - 0.02f);
        chargeMat.color = fever ? new Color(1f, 0.55f, 0.15f, 1f)
                                : Color.Lerp(new Color(0.3f, 0.8f, 1f, 1f), new Color(1f, 0.85f, 0.3f, 1f), f);
    }

    // ================================================================ run reset
    void ResetRun(bool demo)
    {
        foreach (var h in hazards) if (h.tr) Destroy(h.tr.gameObject); hazards.Clear();
        foreach (var o in orbs) if (o.tr) Destroy(o.tr.gameObject); orbs.Clear();
        foreach (var g in ghosts) if (g.tr) Destroy(g.tr.gameObject); ghosts.Clear();

        state = State.Climb;
        side = -1; attached = true; px = side * WALLX; py = 0f; slideTimer = 0f;
        hopT = 1f; hopGain = 0f; hopArc = 0f; hopPerfect = false;
        maxY = 0f; runTime = 0f;
        score = 0; bonusScore = 0; comboC = 0; longestChain = 0; perfects = 0; offs = 0; orbGrab = 0;
        fever = false; feverFlash = 0f;
        voidY = VOID_START; voidSpeed = VOID_MIN;
        camY = 2f; shakeT = 0f;
        attract = demo; attractCd = 0.5f;
        overTimer = 0f; bannerTimer = 0f; tapQueued = false;
        lastGrade = "-";

        nextHazY = HAZ_START_Y; nextOrbY = 22f;

        SetAlpha(dangerTint, 0f); SetAlpha(feverTint, 0f);
        comboText.text = ""; banner.text = "";
        bool portrait = camComp != null && camComp.aspect < 0.95f;
        hint.text = portrait ? "TAP when the core glows GOLD\nto LEAP wall to wall"
                             : "TAP / SPACE to LEAP — kick on the GOLD glow";
        hudScore.gameObject.SetActive(true); hudBest.gameObject.SetActive(true);

        UpdateClimberTransform(0f);
        cam.position = new Vector3(0f, camY, -CamDist());
        cam.rotation = Quaternion.LookRotation(new Vector3(0f, camY + 2f, 0f) - cam.position, Vector3.up);
        RefreshHud();
    }

    // ================================================================ update
    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        fps = Mathf.Lerp(fps, 1f / Mathf.Max(0.0001f, Time.deltaTime), 0.1f);
        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        ReadInput();

        if (state == State.Over) UpdateOver();
        else UpdatePlaying(dt);

        UpdateGhosts(dt);
        UpdateCamera(dt);
        UpdateFx(dt);
        ptrWasDown = ptrDown;
    }

    void ReadInput()
    {
        ptrDown = Input.GetMouseButton(0) || (Input.touchCount > 0 &&
                  Input.GetTouch(0).phase != TouchPhase.Ended && Input.GetTouch(0).phase != TouchPhase.Canceled);
        bool tap = (ptrDown && !ptrWasDown)
                 || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.UpArrow)
                 || Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.Return);
        if (tap)
        {
            if (attract && state == State.Climb) ResetRun(false);  // first tap: take control, fresh run
            else tapQueued = true;
        }
    }

    void UpdatePlaying(float dt)
    {
        runTime += dt;

        // ---- rising void ---- (held still for a brief intro so first-timers can find the rhythm)
        voidSpeed = Mathf.Lerp(VOID_MIN, VOID_MAX, Mathf.Clamp01(maxY / VOID_RAMP));
        float warm = Mathf.Clamp01((runTime - 0.9f) / 1.3f);
        voidY += voidSpeed * warm * dt;

        // ---- leap intent ----
        bool wantLeap = tapQueued;
        if (attract) wantLeap = AttractWantsLeap();
        tapQueued = false;

        if (attached)
        {
            slideTimer += dt;
            py -= SLIDE * dt;
            if (wantLeap) Leap();
        }
        else
        {
            hopT += dt / AIR;
            float t = Mathf.Clamp01(hopT);
            float u = t * t * (3f - 2f * t);          // smoothstep structural rise
            py = hopFromY + hopGain * u;
            px = Mathf.Lerp(-hopSide * WALLX, hopSide * WALLX, u);
            if (hopT >= 1f) Attach();
        }

        if (py > maxY) maxY = py;

        // ---- spawn ahead ----
        while (nextOrbY < maxY + 40f) { SpawnOrb(nextOrbY); nextOrbY += Random.Range(14f, 22f); }
        if (maxY > HAZ_START_Y - 20f)
            while (nextHazY < maxY + 40f) { SpawnHazard(nextHazY); nextHazY += Random.Range(21f, 31f); }

        UpdateHazards(dt);
        UpdateOrbs();
        LayoutRungs();

        // ---- death: void engulf ----
        if (py - RR <= voidY) { Die(true); return; }

        score = Mathf.RoundToInt(maxY * SCORE_PER_UNIT) + bonusScore;
        if (score > best) { best = score; PlayerPrefs.SetInt("wallleap_best", best); PlayerPrefs.Save(); }

        if (runTime > 4.5f && state != State.Over) hint.text = "";
        UpdateClimberTransform(dt);
        RefreshHud();

        if (attract && (runTime > 90f || maxY > 900f)) ResetRun(true);
    }

    int bonusScore;

    // ---- the kick ----
    void Leap()
    {
        // grade the timing
        bool perfect = slideTimer >= PERFECT_LO && slideTimer <= PERFECT_HI;
        hopPerfect = perfect;
        float gain = perfect ? GAIN_PERFECT : GAIN_OFF;
        if (fever) gain += FEVER_BONUS;

        hopFromY = py; hopGain = gain; hopArc = 0.75f + gain * 0.16f;
        hopSide = -side; hopT = 0f; attached = false;

        int mult = fever ? 2 : 1;
        if (perfect)
        {
            perfects++; comboC++;
            if (comboC > longestChain) longestChain = comboC;
            bonusScore += mult * (10 + comboC * 2);
            lastGrade = "PERFECT";

            int[] pent = { 0, 2, 4, 7, 9, 12, 14, 16, 19, 21, 24, 26, 28 };
            float semis = pent[Mathf.Min(comboC - 1, pent.Length - 1)];
            Juice.Blip(523.25f * Mathf.Pow(2f, semis / 12f), 0.09f, 0.4f);
            Juice.Blip(1046f, 0.05f, 0.22f);
            Juice.Pop(new Vector3(px, py, 0f), new Color(1f, 0.92f, 0.5f), 8);
            feverFlash = Mathf.Max(feverFlash, 0.7f);
            if (!fever && comboC >= FEVER_NEED) IgniteFever();
        }
        else
        {
            offs++; comboC = 0;
            lastGrade = slideTimer < PERFECT_LO ? "EARLY" : "LATE";
            if (fever) { fever = false; banner.text = ""; }
            Juice.Blip(196f, 0.09f, 0.32f);
        }

        Juice.Shake(perfect ? 0.08f : 0.05f);
        if (fever) SpawnGhost();
    }

    void Attach()
    {
        attached = true;
        side = hopSide;
        px = side * WALLX;
        py = hopFromY + hopGain;
        slideTimer = 0f;
        hopT = 1f;

        // grabbed a spiked patch on this wall? -> death
        if (HazardAt(side, py)) { Die(false); return; }

        Juice.Blip(side < 0 ? 320f : 380f, 0.05f, 0.2f);
    }

    void IgniteFever()
    {
        fever = true;
        banner.text = "FEVER  x2"; banner.color = new Color(1f, 0.8f, 0.3f); bannerTimer = 1.2f;
        Juice.Blip(660f, 0.14f, 0.4f); Juice.Blip(990f, 0.12f, 0.3f);
        Juice.Shake(0.22f); feverFlash = 1.3f;
    }

    // ================================================================ hazards
    void SpawnHazard(float y)
    {
        // place on the wall the climber is LESS likely to be safely climbing toward:
        // a random wall, but never so dense that both walls block the same altitude.
        int sd = (Random.value < 0.5f) ? -1 : 1;
        // keep a clear neighbour: skip if an existing live hazard is within 9 units on the same-ish band
        foreach (var h in hazards)
            if (h.live && Mathf.Abs(h.y - y) < 10f) { sd = -h.side; }

        var root = new GameObject("Hazard").transform;
        var bar = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(bar);
        bar.transform.SetParent(root, false);
        bar.transform.localScale = new Vector3(0.7f, HAZ_HALF * 2f, 1.3f);
        bar.transform.localPosition = Vector3.zero;
        var warn = Mat(new Color(0.92f, 0.14f, 0.12f), 0.1f, 0.4f, 0.5f);
        bar.GetComponent<Renderer>().sharedMaterial = warn;

        // spikes
        for (int i = -1; i <= 1; i++)
        {
            var sp = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(sp);
            sp.transform.SetParent(root, false);
            sp.transform.localScale = new Vector3(0.55f, 0.4f, 0.4f);
            sp.transform.localPosition = new Vector3(-sd * 0.5f, i * HAZ_HALF * 0.7f, 0f);
            sp.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            sp.GetComponent<Renderer>().sharedMaterial = MatUnlit(new Color(1f, 0.8f, 0.2f));
        }
        var glow = MatUnlit(new Color(1f, 0.3f, 0.2f, 1f));
        var edge = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(edge);
        edge.transform.SetParent(root, false);
        edge.transform.localScale = new Vector3(0.16f, HAZ_HALF * 2f, 1.4f);
        edge.transform.localPosition = new Vector3(-sd * 0.42f, 0f, 0f);
        edge.GetComponent<Renderer>().sharedMaterial = glow;

        root.position = new Vector3(sd * (WALLX + 0.1f), y, -0.2f);
        hazards.Add(new Hazard { tr = root, glow = glow, side = sd, y = y, live = true });
    }

    void UpdateHazards(float dt)
    {
        for (int i = hazards.Count - 1; i >= 0; i--)
        {
            var h = hazards[i];
            h.y -= HAZ_VY * dt;
            h.tr.position = new Vector3(h.side * (WALLX + 0.1f), h.y, -0.2f);
            float pulse = 0.7f + Mathf.Sin(Time.time * 6f + i) * 0.3f;
            h.glow.color = new Color(1f, 0.3f * pulse, 0.2f * pulse, 1f);

            // if clung to this wall and the descending patch reaches us -> death
            if (state == State.Climb && attached && side == h.side && Mathf.Abs(py - h.y) < HAZ_HALF + RR)
            { Die(false); return; }

            if (h.y < camY - 26f) { Destroy(h.tr.gameObject); hazards.RemoveAt(i); }
        }
    }

    bool HazardAt(int sd, float y)
    {
        foreach (var h in hazards)
            if (h.live && h.side == sd && Mathf.Abs(y - h.y) < HAZ_HALF + RR) return true;
        return false;
    }

    // ================================================================ orbs
    void SpawnOrb(float y)
    {
        var o = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(o);
        o.name = "Orb";
        o.transform.localScale = Vector3.one * 0.5f;
        float x = Random.Range(-1.1f, 1.1f);
        var mat = MatUnlit(new Color(1f, 0.85f, 0.3f));
        o.GetComponent<Renderer>().sharedMaterial = mat;
        o.transform.position = new Vector3(x, y, 0f);
        orbs.Add(new Orb { tr = o.transform, mat = mat, y = y, x = x, live = true });
    }

    void UpdateOrbs()
    {
        for (int i = orbs.Count - 1; i >= 0; i--)
        {
            var o = orbs[i];
            if (!o.live) { if (o.y < camY - 26f) { Destroy(o.tr.gameObject); orbs.RemoveAt(i); } continue; }
            o.tr.Rotate(0f, 120f * Time.deltaTime, 0f, Space.Self);
            float dx = px - o.x, dy = py - o.y;
            if (dx * dx + dy * dy < 0.85f * 0.85f)
            {
                o.live = false; o.tr.gameObject.SetActive(false);
                orbGrab++;
                bonusScore += (fever ? 2 : 1) * 25;
                Juice.Blip(880f, 0.06f, 0.35f); Juice.Blip(1320f, 0.05f, 0.22f);
                Juice.Pop(new Vector3(o.x, o.y, 0f), new Color(1f, 0.9f, 0.4f), 7);
            }
            if (o.y < camY - 26f) { Destroy(o.tr.gameObject); orbs.RemoveAt(i); }
        }
    }

    // ================================================================ death / over
    void Die(bool engulf)
    {
        state = State.Over;
        fever = false;
        if (score > best) { best = score; PlayerPrefs.SetInt("wallleap_best", best); PlayerPrefs.Save(); }
        Juice.Lose(); Juice.Shake(0.55f);
        Juice.Pop(new Vector3(px, py, 0f), engulf ? new Color(1f, 0.4f, 0.15f) : new Color(1f, 0.25f, 0.2f), 22);
        hint.text = "";
        hudScore.gameObject.SetActive(false); hudBest.gameObject.SetActive(false);
        bool portrait = camComp != null && camComp.aspect < 0.95f;
        string tail = portrait ? "\n\nTAP to climb again" : "\n\nTAP / R  to climb again";
        banner.text = (engulf ? "ENGULFED!" : "SPIKED!") + "\nSCORE  " + score + "\nBEST  " + best + tail;
        banner.color = Color.white; bannerTimer = 999f;
        overTimer = 2.6f;
    }

    void UpdateOver()
    {
        if (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Space) || (ptrDown && !ptrWasDown))
            ResetRun(false);
        else if (attract) { overTimer -= Time.deltaTime; if (overTimer <= 0f) ResetRun(true); }
        tapQueued = false;
    }

    // ================================================================ idle-demo autopilot
    // Kick in the middle of the PERFECT window every cycle, but DELAY the kick if the wall we'd land
    // on carries a spiked patch across our landing band (wait a beat for it to descend past). Never
    // stalls: if the void is closing, it kicks regardless. On death it auto-restarts.
    bool AttractWantsLeap()
    {
        if (state != State.Climb || !attached) return false;
        attractCd -= Time.deltaTime;
        if (attractCd > 0f) return false;

        // ESCAPE: if a spiked patch is descending onto our CURRENT wall, kick away NOW (overrides timing)
        foreach (var h in hazards)
            if (h.live && h.side == side)
            {
                float d = h.y - py;
                if (d > -(HAZ_HALF + RR) && d < HAZ_HALF + RR + 1.3f) { attractCd = 0.05f; return true; }
            }

        float target = (PERFECT_LO + PERFECT_HI) * 0.5f;   // aim dead-centre of the window
        if (slideTimer < target) return false;

        int landSide = -side;
        float landY = py + (fever ? GAIN_PERFECT + FEVER_BONUS : GAIN_PERFECT);
        bool blocked = false;
        foreach (var h in hazards)
            if (h.live && h.side == landSide && Mathf.Abs(landY - h.y) < HAZ_HALF + RR + 0.3f) { blocked = true; break; }

        bool voidClose = (py - voidY) < 9f;   // don't dawdle when death is near
        if (blocked && !voidClose && slideTimer < PERFECT_HI + 0.5f) return false;

        attractCd = 0.05f;
        return true;
    }

    // ================================================================ trail
    void SpawnGhost()
    {
        if (ghosts.Count > 12) return;
        var q = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(q); q.name = "Ghost";
        q.transform.position = new Vector3(px, py, 0f);
        q.transform.localScale = new Vector3(0.7f, 0.82f, 0.7f);
        var mat = MatUnlit(new Color(1f, 0.82f, 0.35f, 0.5f));
        q.GetComponent<Renderer>().sharedMaterial = mat;
        ghosts.Add(new Ghost { tr = q.transform, mat = mat, life = 0.4f });
    }

    void UpdateGhosts(float dt)
    {
        for (int i = ghosts.Count - 1; i >= 0; i--)
        {
            var g = ghosts[i];
            g.life -= dt;
            var c = g.mat.color; c.a = Mathf.Clamp01(g.life / 0.4f) * 0.5f; g.mat.color = c;
            g.tr.localScale *= 1f + dt * 0.6f;
            if (g.life <= 0f) { Destroy(g.tr.gameObject); ghosts.RemoveAt(i); }
        }
    }

    // ================================================================ climber transform / fx
    void UpdateClimberTransform(float dt)
    {
        float bump = attached ? 0f : hopArc * Mathf.Sin(Mathf.PI * Mathf.Clamp01(hopT));
        climber.position = new Vector3(px, py + bump, 0f);

        // face the leap direction; lean into the wall when clung
        float targetYaw = attached ? (side < 0 ? -22f : 22f) : (hopSide < 0 ? -55f : 55f);
        float spin = fever ? Mathf.Sin(Time.time * 20f) * 6f : 0f;
        Quaternion want = Quaternion.Euler(0f, targetYaw + spin, attached ? 0f : (hopSide < 0 ? 12f : -12f));
        body.localRotation = dt > 0f ? Quaternion.Slerp(body.localRotation, want, 1f - Mathf.Exp(-dt * 14f)) : want;

        // squash on attach
        float sq = attached ? Mathf.Lerp(1.25f, 1f, Mathf.Clamp01(slideTimer / 0.18f)) : 1f;
        body.localScale = new Vector3(2f - sq, sq, 2f - sq);

        // CORE = the leap-window readout
        Color coreCol;
        if (!attached) coreCol = new Color(0.5f, 0.85f, 1f);
        else if (slideTimer < PERFECT_LO) coreCol = new Color(0.28f, 0.55f, 0.95f);      // not yet
        else if (slideTimer <= PERFECT_HI) coreCol = new Color(1f, 0.85f, 0.3f);         // GO (window open)
        else coreCol = new Color(1f, 0.35f, 0.28f);                                       // late
        coreMat.color = Color.Lerp(coreMat.color, coreCol, 1f - Mathf.Exp(-dt * 18f));
        float pulse = (attached && slideTimer >= PERFECT_LO && slideTimer <= PERFECT_HI)
                      ? 1.1f + Mathf.Sin(Time.time * 24f) * 0.14f : 1f;
        core.localScale = Vector3.one * 0.5f * pulse;
    }

    // ================================================================ camera
    float CamDist()
    {
        float aspect = Mathf.Max(0.35f, camComp != null ? camComp.aspect : 1.6f);
        // pull back when the frame is narrow (portrait) so both walls stay on screen
        return 11f + Mathf.Clamp((1.25f - aspect), 0f, 0.95f) * 6.5f;
    }

    void UpdateCamera(float dt)
    {
        if (camComp == null) return;
        AdjustHud();

        // follow height; keep the climber in the lower-middle so the shaft above is visible
        float wantY = py + 1.7f;
        camY = Mathf.SmoothDamp(camY, wantY, ref camVel2, 0.16f);

        float targetFov = FOV + (fever ? 6f : 0f);
        camComp.fieldOfView = Mathf.Lerp(camComp.fieldOfView, targetFov, dt * 3f);

        Vector3 want = new Vector3(0f, camY, -CamDist());
        cam.position = Vector3.SmoothDamp(cam.position, want, ref camVel, 0.12f);
        Quaternion look = Quaternion.LookRotation(new Vector3(0f, camY + 1.6f, 0f) - cam.position, Vector3.up);
        cam.rotation = look;
        if (shakeT > 0.001f)
        {
            shakeT = Mathf.Lerp(shakeT, 0f, dt * 9f);
            cam.rotation = look * Quaternion.Euler(Random.insideUnitSphere * shakeT * 2f);
        }

        // keep walls & void filling the view around the camera
        if (lWall) lWall.position = new Vector3(0f, camY, 0f);
        if (rWall) rWall.position = new Vector3(0f, camY, 0f);
        if (voidRoot) voidRoot.position = new Vector3(0f, voidY, 0f);
    }

    void UpdateFx(float dt)
    {
        if (feverFlash > 0f) feverFlash = Mathf.Max(0f, feverFlash - dt * 2f);

        // wall rims: brighten the wall the climber is on
        float lb = side < 0 ? 1f : 0.5f, rb = side < 0 ? 0.5f : 1f;
        if (lWallMat != null) lWallMat.color = new Color(0.1f, 0.62f, 0.82f) * lb;
        if (rWallMat != null) rWallMat.color = new Color(0.7f, 0.14f, 0.58f) * rb;

        // fever golden bloom
        float fA = (fever && state != State.Over) ? 0.07f + Mathf.Sin(Time.time * 9f) * 0.02f : 0f;
        var fr = feverTint.GetComponent<Renderer>();
        SetAlpha(feverTint, Mathf.MoveTowards(fr.sharedMaterial.color.a, fA, dt * 1.4f));

        // danger vignette as the void closes
        float gap = py - voidY;
        float dA = (state != State.Over && gap < DANGER_GAP) ? Mathf.Clamp01(1f - gap / DANGER_GAP) * 0.32f : 0f;
        var dr = dangerTint.GetComponent<Renderer>();
        SetAlpha(dangerTint, Mathf.MoveTowards(dr.sharedMaterial.color.a, dA, dt * 2.5f));
        if (state == State.Climb && gap < DANGER_GAP * 0.5f) Juice.Shake(0.05f);

        // void lip flicker
        if (voidTopMat != null) voidTopMat.color = new Color(1f, 0.4f + Mathf.Sin(Time.time * 12f) * 0.1f, 0.12f);

        // combo readout
        if (comboC >= 2 && state != State.Over)
        {
            bool portrait = camComp != null && camComp.aspect < 0.95f;
            comboText.text = (fever ? "FEVER x2  ·  " : "") + "CHAIN x" + comboC;
            comboText.color = fever ? new Color(1f, 0.82f, 0.32f) : new Color(0.75f, 1f, 0.95f);
            comboText.characterSize = ((portrait ? 0.05f : 0.078f) + feverFlash * 0.026f) * hudScale;
        }
        else comboText.text = "";

        if (bannerTimer > 0f && state != State.Over)
        {
            bannerTimer -= dt;
            if (bannerTimer <= 0f) banner.text = "";
        }

        if (showDbg)
            dbg.text = string.Format(
                "fps {0:00}  state {1}  attract {2}\nside {3}  attached {4}  slideT {5:0.000}  grade {6}\npy {7:0.0}  maxY {8:0.0}  voidY {9:0.0}  gap {10:0.0}  vSpd {11:0.0}\nchain {12} (max {13})  fever {14}  P {15}  off {16}  orbs {17}\nscore {18}  haz {19}  orbs# {20}",
                fps, state, attract, side, attached, slideTimer, lastGrade,
                py, maxY, voidY, py - voidY, voidSpeed,
                comboC, longestChain, fever, perfects, offs, orbGrab,
                score, hazards.Count, orbs.Count);
    }

    void RefreshHud()
    {
        if (hudScore) hudScore.text = "SCORE  " + score + "\nHEIGHT  " + Mathf.RoundToInt(maxY) + " m";
        if (hudBest) hudBest.text = "BEST\n" + best;
    }

    void SetAlpha(Transform t, float a)
    {
        var r = t.GetComponent<Renderer>();
        if (r == null) return;
        var c = r.sharedMaterial.color; c.a = a; r.sharedMaterial.color = c;
    }
}
