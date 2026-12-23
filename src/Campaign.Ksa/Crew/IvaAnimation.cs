using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using Core;
using HarmonyLib;
using KSA;
using RenderCore;

namespace Campaign.Ksa.Crew;

/// KSP's seated IVA kerbals, alive in KSP's ported cabins: KSP's own clips (tools/port_ksp_iva_anim.py) played by a
/// small state machine and blended by each kerbal's mood (g-force, spin, speed and nearby explosions against their own
/// courage, stupidity and badass). It takes over KSA's seated idle for the rigs the export has clips for; without them
/// nothing changes.
internal static class IvaAnimation
{
    private static Rig[] rigs = [];
    private static readonly ConditionalWeakTable<KittenRenderable, StrongBox<Driver?>> Drivers = new();
    private static readonly AccessTools.FieldRef<KittenRenderable, CharacterAvatar> Avatar =
        AccessTools.FieldRefAccess<KittenRenderable, CharacterAvatar>("_characterAvatar");
    [ThreadStatic] private static IVASeat? seat;
    private static float defaultPotential = 0.5f;
    private static Dictionary<string, float> potentials = [];

    internal static void Install(Harmony harmony, string directory)
    {
        string file = Path.Combine(directory, "animator.json");
        if (!File.Exists(file)) return;
        using (var doc = JsonDocument.Parse(File.ReadAllText(file)))
            rigs = doc.RootElement.EnumerateObject().Select(r => new Rig(r.Value)).ToArray();
        harmony.Patch(AccessTools.Method(typeof(IVASeat), nameof(IVASeat.UpdateSeatedRenderable)),
            prefix: new HarmonyMethod(typeof(IvaAnimation), nameof(Enter)), postfix: new HarmonyMethod(typeof(IvaAnimation), nameof(Leave)));
        harmony.Patch(AccessTools.Method(typeof(KittenRenderable), "UpdateSeatedAnimationState"),
            prefix: new HarmonyMethod(typeof(IvaAnimation), nameof(Animate)));
        string fear = Path.Combine(directory, "explosions.json");
        if (File.Exists(fear))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(fear));
            defaultPotential = doc.RootElement.GetProperty("default").GetSingle();
            potentials = doc.RootElement.GetProperty("parts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetSingle());
        }
        harmony.Patch(AccessTools.Method(typeof(ExplosionSystem), nameof(ExplosionSystem.SpawnForDestruction)),
            postfix: new HarmonyMethod(typeof(IvaAnimation), nameof(Exploded)));
    }

    /// A part blowing up stirs every seated kerbal. Its reach is 100 m times its explosionPotential: inside it they take
    /// fright, the more the nearer; past it they cheer, the more the farther, out to 2.5 km from the active ship. A ship
    /// blowing up whole counts as one part of the default potential.
    private static void Exploded(in ExplosionContext context)
    {
        if (Program.ControlledVehicle is not { } active || context.Vehicle is not { } ship) return;
        double distance = ship == active ? context.Part?.PositionVehicleAsmb.Length() ?? 0
            : ship.Parent == active.Parent ? (ship.Orbit.StateVectors.PositionCci - active.Orbit.StateVectors.PositionCci).Length() : double.PositiveInfinity;
        if (distance > 2500) return;
        float reach = 100f * potentials.GetValueOrDefault(context.Part?.Template.Id ?? "", defaultPotential);
        foreach (var (_, box) in Drivers) if (box.Value is { } driver) driver.Fear = reach - (float)distance;
    }

    /// The mood a body's animator shows (proofs); null under KSA's own idle.
    internal static float? Mood(KittenRenderable body) => Drivers.TryGetValue(body, out var box) && box.Value is { } d ? d.Expression : null;

    /// Whether the body holds a pose its seating may be measured on: always for KSA's own idle, and for
    /// KSP's animation only while it shows the rest pose (its first frames), so a turning head never moves the seat.
    internal static bool Steady(KittenRenderable body) => !Drivers.TryGetValue(body, out var box) || box.Value is not { } d || d.AtRest;

    /// What a body's animator plays (proofs): each layer's state and the mood driving them; null under KSA's own idle.
    internal static string? Playing(KittenRenderable body) => Drivers.TryGetValue(body, out var box) && box.Value is { } d ? d.Playing : null;

    private static void Enter(IVASeat __instance) => seat = __instance;
    private static void Leave() => seat = null;

    private static bool Animate(KittenRenderable __instance, double dt)
    {
        if (seat is not { } s) return true;
        if (!Drivers.TryGetValue(__instance, out var box)) Drivers.Add(__instance, box = new(Create(__instance, s)));
        if (box.Value is not { } driver) return true;
        Avatar(__instance).Core.State = CharacterAvatar.CharacterState.Cockpit;
        if (driver.Model.ShouldUpdate) driver.Tick(Universe.SimulationSpeed > 0 ? (float)dt : 0f);
        driver.Model.SetAnimation(driver, 0f);
        return false;
    }

    private static Driver? Create(KittenRenderable body, IVASeat on)
    {
        AnimatedRenderable model = Avatar(body).Core.CharacterModel;
        string? skeleton = model.GltfAssetRef.Skeleton?.Id.ToString();
        if (!Interiors.Ported(on) || rigs.FirstOrDefault(r => r.Skeleton == skeleton) is not { } rig || !rig.Load(model.Skeleton.BoneNames)) return null;
        model.AnimProcessors.RemoveAll(p => p is CatEyeAnim or CatExpressionAnim);  // KSP's faces and eyes come from its animator alone
        string name = Universe.KittenRoster.Find(on.AssignedKittenHash)?.Name ?? "";
        return new Driver(rig, model, Temper(name));
    }

    /// A kerbal's courage, stupidity and badass, which KSP's moods turn on: the crew roster's, else the veterans'
    /// (Jeb, Bill, Bob, Val, as in a sandbox), else drawn from the name, so that no two strangers react alike.
    private static (float Courage, float Stupidity, bool Badass) Temper(string name)
    {
        if ((CampaignRuntime.State?.Crew.Find(name) ?? CampaignRuntime.Content.Crew.Veterans.FirstOrDefault(v => v.Name == name)) is { } k)
            return ((float)k.Courage, (float)k.Stupidity, k.Badass);
        static float Draw(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text) hash = (hash ^ c) * 16777619;
            return hash / (float)uint.MaxValue;
        }
        return (Draw(name + "/courage"), Draw(name + "/stupidity"), false);
    }

    private sealed class Motion(int clip, int param, float[] thresholds, Motion[] children)
    {
        public readonly int Clip = clip, Param = param;
        public readonly float[] Thresholds = thresholds;
        public readonly Motion[] Children = children;
    }

    private sealed record Transition(int To, float Duration, (int Param, bool Value)[] When);
    private sealed record State(string Name, Motion Motion, float Speed, Transition[] Transitions);
    private sealed record Layer(State[] States, int Default);

    /// One rig's animator, as the port tool wrote it (animator.json); its clips load on first use.
    private sealed class Rig
    {
        public readonly string Skeleton;
        public readonly string[] Gltf;
        public readonly float[] Length;
        public readonly bool[] Loop;
        private readonly string[][] boneNames;
        public int[][] Bones = [], LayerBones = [];  // each clip's and each layer's animated bones, in the game's numbering
        public readonly int Seated, Expression, Variance, Secondary, IdleFloat, IsIdle, HasHelmet, ParamCount;
        public readonly Layer[] Layers;
        public readonly float ExpressionRate, VarianceRate, VarianceEvery, SecondaryRate, SecondaryEvery, IdleEvery, IdleShare;
        public readonly int IdleChoices;
        public AnimationAssetRef[]? Clips;
        private bool failed;

        public Rig(JsonElement json)
        {
            Skeleton = json.GetProperty("skeleton").GetString()!;
            var clips = json.GetProperty("clips").EnumerateObject().ToArray();
            var index = clips.Select((c, i) => (c.Name, i)).ToDictionary(c => c.Name, c => c.i);
            Gltf = clips.Select(c => c.Value.GetProperty("gltf").GetString()!).ToArray();
            Length = clips.Select(c => c.Value.GetProperty("length").GetSingle()).ToArray();
            Loop = clips.Select(c => c.Value.GetProperty("loop").GetBoolean()).ToArray();
            boneNames = clips.Select(c => c.Value.GetProperty("bones").EnumerateArray().Select(b => b.GetString()!).ToArray()).ToArray();
            Seated = index[json.GetProperty("seated").GetString()!];
            var names = json.GetProperty("parameters").EnumerateArray().Select(p => p.GetString()!).ToList();
            int P(string name) => names.IndexOf(name) is >= 0 and var i ? i : throw new InvalidDataException("no parameter " + name);
            (Expression, Variance, Secondary, IdleFloat, IsIdle, HasHelmet, ParamCount) =
                (P("Expression"), P("Variance"), P("SecondaryVariance"), P("IdleFloatController"), P("isIdle"), P("hasHelmet"), names.Count);
            Motion M(JsonElement m) => m.ValueKind == JsonValueKind.String ? new(index[m.GetString()!], -1, [], [])
                : new(-1, P(m.GetProperty("param").GetString()!),
                    m.GetProperty("children").EnumerateArray().Select(c => c.GetProperty("threshold").GetSingle()).ToArray(),
                    m.GetProperty("children").EnumerateArray().Select(c => M(c.GetProperty("motion"))).ToArray());
            Layers = json.GetProperty("layers").EnumerateArray().Select(l =>
            {
                var states = l.GetProperty("states").EnumerateArray().Select(s => new State(s.GetProperty("name").GetString()!, M(s.GetProperty("motion")), s.GetProperty("speed").GetSingle(),
                    s.GetProperty("transitions").EnumerateArray().Select(t => new Transition(t.GetProperty("to").GetInt32(), t.GetProperty("duration").GetSingle(),
                        t.GetProperty("conditions").EnumerateArray().Select(c => (P(c.GetProperty("param").GetString()!), c.GetProperty("mode").GetString() switch
                        {
                            "If" => true,
                            "IfNot" => false,
                            var mode => throw new InvalidDataException("condition " + mode),
                        })).ToArray())).ToArray())).ToArray();
                return new Layer(states, l.GetProperty("default").GetInt32());
            }).ToArray();
            var tuning = json.GetProperty("tuning");
            float T(string name, float ksp) => tuning.TryGetProperty(name, out var v) ? v.GetSingle() : ksp;
            (ExpressionRate, VarianceRate, VarianceEvery) = (T("expressionLerpRate", 1), T("varianceLerpRate", 1), T("varianceUpdateInterval", 1));
            (SecondaryRate, SecondaryEvery, IdleEvery) = (T("secondaryVarianceLerpRate", 1), T("secondaryVarianceUpdateInterval", 1), T("idleUpdateInterval", 10));
            IdleShare = ((int)T("idlePlayChance", 10) + 1) / 100f;  // the rolls that play a clip: 0 up to the chance, of 0 to 99
            // The bare-headed idle tree's clips beyond its short loop (threshold 0): those a seated kerbal can play.
            IdleChoices = Layers[0].States.SelectMany(s => s.Transitions).Where(t => t.When.Contains((HasHelmet, false)))
                .Select(t => Layers[0].States[t.To].Motion).Where(m => m.Param == IdleFloat).Select(m => (int)m.Thresholds[^1]).DefaultIfEmpty(0).Max();
        }

        public bool Load(List<string>? skeleton)
        {
            if (Clips is null && !failed)
            {
                try
                {
                    var system = Program.Instance.SuperMeshRenderSystem.AnimationClipSystem;
                    Clips = Gltf.Select(id => system.GetOrLoad(new AssetName(id))).ToArray();
                    // Bones by name: the game numbers a skeleton depth first from its root joint, which no clip moves.
                    var names = skeleton ?? throw new InvalidDataException("the skeleton has no bone names");
                    Bones = boneNames.Select(clip => clip.Select(n => names.IndexOf(n)).Where(b => b > 0).ToArray()).ToArray();
                    LayerBones = Layers.Select(layer =>
                    {
                        var bones = new SortedSet<int>();
                        void Add(Motion m) { if (m.Clip >= 0) bones.UnionWith(Bones[m.Clip]); foreach (var c in m.Children) Add(c); }
                        foreach (var state in layer.States) Add(state.Motion);
                        return bones.ToArray();
                    }).ToArray();
                }
                catch (Exception e)
                {
                    failed = true;
                    Log.Error($"[Crew] seated moves of {Skeleton}: clips did not load, KSA's seated idle stays: {e.Message}");
                }
            }
            return Clips is not null;
        }
    }

    /// One state machine layer at play: its state and normalised time, and the state it fades into.
    private sealed class Run(int state)
    {
        public int State = state, Next = -1;
        public float Time, NextTime, Fade, FadeLength;
        public bool Wrapped;  // its state finished a cycle on the last step
    }

    /// Weighted sum of poses for one bone, normalised at the end as Mecanim mixes its blend trees.
    private struct Blend
    {
        private float3 t, s;
        private floatQuat q;
        public float W;

        public void Add(in TransformTRS x, float w, floatQuat near)
        {
            t += x.Translation * w;
            s += x.Scale * w;
            q += x.Rotation * (floatQuat.Dot(x.Rotation, near) < 0 ? -w : w);
            W += w;
        }

        public readonly TransformTRS Pose => new() { Translation = t, Rotation = floatQuat.Normalize(q), Scale = s };
    }

    /// A value that wanders between 0 and 1, easing towards a place drawn anew every so often.
    private struct Drift(float every, float rate)
    {
        public float At;
        private float to, clock = Random.Shared.NextSingle() * every;  // its own clock, so that a crew does not move in step

        public void Step(float dt)
        {
            if ((clock += dt) >= every) (clock, to) = (0f, Random.Shared.NextSingle());
            At = float.Lerp(At, to, Math.Min(dt * rate, 1f));
        }
    }

    /// One seated kerbal: their mood feeding the animator, sampled as one never-ending animation.
    private sealed class Driver : IAnimation
    {
        public readonly AnimatedRenderable Model;
        public bool AtRest = true;
        private readonly Rig rig;
        private readonly (float Courage, float Stupidity, bool Badass) temper;
        private readonly float4 joys, dreads;  // what floating (0 to 1), speed (m/s), spin (rad/s) and fear are worth to them
        private readonly float calming, shaking;  // how fast fear fades, calm and panicking
        public float Fear;
        private readonly float[] p, recent = new float[20];
        private readonly Run[] runs;
        private readonly TransformTRS[] rest, scratch;
        private readonly Blend[] blend;
        private readonly List<(int Clip, float Weight)> leaves = [];
        private int frame, restFrames = 2;
        private Drift variance, secondary;
        private double total;  // of the recent moods
        private float expression, idleTimer, gee = 1, speed, spin;
        private bool falling;

        public Driver(Rig rig, AnimatedRenderable model, (float Courage, float Stupidity, bool Badass) temper)
        {
            this.rig = rig;
            Model = model;
            this.temper = temper;
            var (courage, stupidity, badass) = temper;
            // The dim enjoy everything more and fear less; speed is a joy to the badass and a dread to the rest.
            float zest = 1f + 2f * stupidity;
            joys = new(0.6f * zest, badass ? 0.01f * zest : 0f, stupidity / 40f * zest, -zest);
            dreads = new(0f, badass ? 0f : 0.01f * (1f - stupidity), badass ? 0.01f : 0.02f, 1f / (1f + stupidity));
            // The brave get over a fright sooner, and all of them faster once the worst is past.
            (calming, shaking) = (60f * MathF.Log(1f - 0.5f * courage), 60f * MathF.Log(1f - 0.2f * courage));
            (variance, secondary) = (new(rig.VarianceEvery, rig.VarianceRate), new(rig.SecondaryEvery, rig.SecondaryRate));
            idleTimer = Random.Shared.NextSingle() * rig.IdleEvery;
            p = new float[rig.ParamCount];
            runs = rig.Layers.Select(l => new Run(l.Default)).ToArray();
            int bones = model.Skeleton.BoneCount;
            (rest, scratch, blend) = (new TransformTRS[bones], new TransformTRS[bones], new Blend[bones]);
            // The rig's own pose under what the clips leave alone (its root node), then KSP's stored seated pose.
            if (model.Skeleton.DefaultLocalPose is { } bind)
                for (int i = 0; i < bones; i++) rest[i] = TransformTRS.FromMatrix(bind[i]);
            else Array.Fill(rest, new TransformTRS());
            rig.Clips![rig.Seated].Sample(0f, rest);
            rest.CopyTo(scratch, 0);
        }

        public float AnimLength => 1f;
        public float Expression => expression;

        public string Playing => string.Join(" | ", runs.Select((r, i) => rig.Layers[i].States[r.State].Name + (r.Next >= 0 ? " > " + rig.Layers[i].States[r.Next].Name : "")))
            + $" | expression {expression:0.00} variance {variance.At:0.00}/{secondary.At:0.00} idle {p[rig.IsIdle]:0} {p[rig.IdleFloat]:0}"
            + $" | gee {gee:0.00} speed {speed:0.0} spin {spin:0.000} | courage {temper.Courage:0.00} stupidity {temper.Stupidity:0.00}{(temper.Badass ? " badass" : "")}";

        public void Tick(float dt)
        {
            if (dt <= 0f) return;
            // The active vessel's flight, as its crew feels it.
            if (Program.ControlledVehicle is { } v)
            {
                ref readonly StateVectors sv = ref v.Orbit.StateVectors;
                spin = Math.Min((float)v.BodyRates.Length(), 100f);
                // Speed over the ground counts below 5 m/s alone; above it the world moves with the ship, as in KSP.
                double ground = (sv.VelocityCci - double3.Cross(v.Parent.GetAngularVelocityCci(), sv.PositionCci)).Length();
                speed = ground < 5.0 ? (float)ground : 0f;
                // The g-force counts only while descending. Near a circular orbit KSA's climb rate jitters around zero by
                // under a millimetre a second, which flipped that test every few frames and rocked the faces between
                // two moods; a 1 cm/s band keeps the last answer through the jitter and changes no real climb or fall.
                double climb = double3.Dot(sv.VelocityCci, sv.PositionCci.Normalized());
                if (Math.Abs(climb) > 0.01) falling = climb < 0;
                gee = falling ? (float)(v.AccelerationBody.Length() / 9.80665) : 1f;
            }
            Fidget(dt);
            variance.Step(dt);
            secondary.Step(dt);
            // The mood, from terror (-1) to delight (1): joy less dread, averaged over the last frames and eased. The joy
            // of a spin stops growing at 40 rad/s. KSP's 'Kerbal G-Limits' option, off by default there, plays no part.
            float4 felt = new(1f - Math.Min(gee, 1f), speed, Math.Min(spin, 40f), Fear);
            float joy = float4.Dot(joys, felt);
            felt.Z = spin;
            float dread = float4.Dot(dreads, felt), mood = Math.Clamp(joy, 0f, 1f) - Math.Clamp(dread, 0f, 1f);
            Fear *= MathF.Exp(dt * (dread < 0.3f ? calming : shaking));
            (total, recent[frame]) = (total + mood - recent[frame], mood);
            frame = (frame + 1) % recent.Length;
            expression = float.Lerp(expression, (float)(total / recent.Length), Math.Min(dt * rig.ExpressionRate, 1f));
            (p[rig.Expression], p[rig.Variance], p[rig.Secondary], p[rig.HasHelmet]) = (expression, variance.At, secondary.At, 0f);
            for (int i = 0; i < runs.Length; i++) Advance(rig.Layers[i], runs[i], dt);
        }

        // A calm kerbal plays an idle clip now and then, any of the tree's alike, and its short loop otherwise. A roll waits
        // for the playing clip to end, and the next starts on its first frame: none is cut short.
        private void Fidget(float dt)
        {
            if (Math.Abs(expression) > 0.06f) { p[rig.IsIdle] = 0f; return; }
            Run body = runs[0];
            bool idling = p[rig.IsIdle] > 0f && body.Next < 0 && rig.Layers[0].States[body.State].Motion.Param == rig.IdleFloat;
            if ((idleTimer += dt) < rig.IdleEvery || idling && !body.Wrapped) return;
            float roll = Random.Shared.NextSingle() * rig.IdleChoices / rig.IdleShare;
            (idleTimer, p[rig.IsIdle], p[rig.IdleFloat]) = (0f, 1f, roll < rig.IdleChoices ? 1 + (int)roll : 0f);
            if (idling) body.Time = 0f;
        }

        // Mecanim: normalised time over the blended duration; transitions on conditions alone (no exit times in this
        // controller), their durations a share of the state left, nothing interrupting them.
        private void Advance(Layer layer, Run run, float dt)
        {
            State now = layer.States[run.State];
            float length = Duration(now), was = run.Time;
            run.Time += dt * now.Speed / length;
            run.Wrapped = MathF.Floor(run.Time) > MathF.Floor(was);
            if (run.Next >= 0)
            {
                State next = layer.States[run.Next];
                run.NextTime += dt * next.Speed / Duration(next);
                if ((run.Fade += dt) >= run.FadeLength) (run.State, run.Time, run.Next) = (run.Next, run.NextTime, -1);
                return;
            }
            foreach (var t in now.Transitions)
            {
                bool met = true;
                foreach (var c in t.When)
                    if (p[c.Param] != 0f != c.Value) { met = false; break; }
                if (!met) continue;
                (run.Next, run.NextTime, run.Fade, run.FadeLength) = (t.To, 0f, 0f, t.Duration * length);
                break;
            }
        }

        private float Duration(State state)
        {
            leaves.Clear();
            Leaves(state.Motion, 1f);
            float length = 0f;
            foreach (var (clip, w) in leaves) length += w * rig.Length[clip];
            return Math.Max(length, 1e-3f);
        }

        // A 1D blend tree's children, weighted by where its parameter falls between their thresholds.
        private void Leaves(Motion m, float w)
        {
            if (m.Clip >= 0) { leaves.Add((m.Clip, w)); return; }
            float x = p[m.Param];
            float[] at = m.Thresholds;
            int last = at.Length - 1;
            if (x <= at[0]) { Leaves(m.Children[0], w); return; }
            if (x >= at[last]) { Leaves(m.Children[last], w); return; }
            int i = 0;
            while (x > at[i + 1]) i++;
            float f = (x - at[i]) / (at[i + 1] - at[i]);
            if (f < 1f) Leaves(m.Children[i], w * (1f - f));
            if (f > 0f) Leaves(m.Children[i + 1], w * f);
        }

        public void Sample(float time, Span<TransformTRS> output)
        {
            rest.CopyTo(output);
            if (restFrames > 0) { restFrames--; AtRest = true; return; }
            AtRest = false;
            for (int i = 0; i < runs.Length; i++)
            {
                Run run = runs[i];
                Layer layer = rig.Layers[i];
                float fade = run.Next >= 0 ? Math.Clamp(run.Fade / Math.Max(run.FadeLength, 1e-6f), 0f, 1f) : 0f;
                Accumulate(layer.States[run.State], run.Time, 1f - fade);
                if (run.Next >= 0) Accumulate(layer.States[run.Next], run.NextTime, fade);
                // Write defaults: what a state leaves unanimated in its layer goes back to the rest pose.
                foreach (int b in rig.LayerBones[i])
                {
                    blend[b].Add(rest[b], Math.Max(1f - blend[b].W, 0f), rest[b].Rotation);
                    output[b] = blend[b].Pose;
                    blend[b] = default;
                }
            }
        }

        private void Accumulate(State state, float time, float weight)
        {
            if (weight <= 0f) return;
            leaves.Clear();
            Leaves(state.Motion, weight);
            foreach (var (clip, w) in leaves)
            {
                float length = rig.Length[clip];
                rig.Clips![clip].Sample(rig.Loop[clip] ? (time - MathF.Floor(time)) * length : Math.Min(time, 1f) * length, scratch);
                foreach (int b in rig.Bones[clip]) blend[b].Add(scratch[b], w, rest[b].Rotation);
            }
        }
    }
}
