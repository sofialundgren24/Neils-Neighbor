using System;
using System.Collections.Generic;
using NG.Core;
using NG.Data;
using NG.Game;
using NG.State;
using UnityEngine;

namespace NG.World
{
    /// <summary>
    /// Renoveringen man gör själv med fingret. Fasen i renoveringen avgör vad som ska göras:
    ///   fas 1  skrubba bort smutsen (gnugga) och sedan spika fast brädorna (tryck tre gånger per bräda)
    ///   fas 2  välj färg och måla väggarna (dra)
    ///   fas 3  sätt ut blommor (tryck)
    /// Fläckarna läggs ut på de två väggar som kameran ser, så det fungerar med vilken husmodell som helst.
    ///
    /// Bilderna ritas i kod. Lägg en egen PNG i Assets/_Game/Resources/Work/ med namnet nedan så används den i stället:
    ///   T_Work_Dirt, T_Work_Plank, T_Work_Nail, T_Work_Paint, T_Work_Ring, T_Work_Flower,
    ///   T_Work_Sponge, T_Work_Hammer, T_Work_Roller
    /// Reglerna (pris, tid, belöning) ligger i RenovationService.
    /// </summary>
    public class RenovationWork : MonoBehaviour
    {
        public enum Job { Scrub, Hammer, Paint, Decorate }

        /// <summary>Hur mycket som måste gnuggas per fläck, i antal fläckradier.</summary>
        const float ScrubDistance = 2.2f;
        const int HitsPerPlank = 3;
        /// <summary>Räcker att nästan hela väggen är målad, så att ingen letar efter sista fläcken.</summary>
        const float PaintEnough = 0.92f;
        /// <summary>Allt ritas så här långt framför huset mot kameran, så att inget skymmer. Syns inte: kameran saknar perspektiv.</summary>
        const float TowardCamera = 20f;

        static readonly Color Bubble1 = new Color(0.8f, 0.94f, 1f);
        static readonly Color Bubble2 = Color.white;
        static readonly Color Spark1 = new Color(1f, 0.84f, 0.35f);
        static readonly Color Spark2 = new Color(0.85f, 0.7f, 0.5f);
        static readonly Color[] FlowerTints =
        {
            new Color(1f, 0.62f, 0.78f), new Color(1f, 0.86f, 0.45f), new Color(0.8f, 0.68f, 1f), Color.white
        };

        sealed class Spot
        {
            public Vector3 pos;
            public Transform main, extra;
            public Material mainMat, extraMat;
            public Vector2 size;
            public float tilt;
            public float amount; // 0..1
            public bool done;
            public float punch;  // 1 -> 0, liten studs
            public float shown;  // 0 -> 1, poppar fram
        }

        GameSession _s;
        WorldView _world;
        Juice _juice;
        Camera _cam;
        Mesh _quad;
        readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>();
        readonly List<Texture2D> _ownTextures = new List<Texture2D>();
        readonly List<Spot> _spots = new List<Spot>();
        Transform _root;

        Transform _tool;
        Material _toolMat;
        float _toolSwing;
        float _toolUntil;
        Vector2 _lastPos;
        bool _pressing;
        float _nextFx;
        float _advanceAt;
        Action _finished;

        public PlacedObjectState House { get; private set; }
        public bool Active => House != null;
        public Job Current { get; private set; }
        /// <summary>Höjs när UI:t behöver bygga om sin ruta (nytt moment eller ny färg).</summary>
        public int Version { get; private set; }
        /// <summary>Vald fasad. Null = husets originalfärg.</summary>
        public FacadeDefinition Facade { get; private set; }

        public void Bind(GameSession session, WorldView world)
        {
            _s = session;
            _world = world;
            TryGetComponent(out _juice);
        }

        void OnDestroy()
        {
            Clear();
            foreach (var t in _ownTextures) Destroy(t);
            if (_quad != null) Destroy(_quad);
        }

        // ---------- Start och slut ----------

        /// <summary>Börja eller fortsätt arbetet på ett hus som är betalt. finished anropas när allt är gjort.</summary>
        public bool Begin(PlacedObjectState house, Action finished)
        {
            _cam = Camera.main;
            if (_cam == null || !_s.Renovation.NeedsWork(house) || !_world.TryGetView(house.instanceId, out _)) return false;
            Clear();
            House = house;
            Facade = null;
            _finished = finished;
            StartJob();
            return true;
        }

        /// <summary>Lämna arbetet. Det betalda finns kvar och kan fortsättas när som helst.</summary>
        public void Stop()
        {
            Clear();
            House = null;
            _finished = null;
            Version++;
        }

        public void ChooseFacade(FacadeDefinition facade)
        {
            Facade = facade;
            foreach (var s in _spots)
                if (s.done && Current == Job.Paint) s.mainMat.color = PaintColor;
            if (_toolMat != null && Current == Job.Paint) _toolMat.color = PaintColor;
            Version++;
        }

        public Color PaintColor => Facade != null ? Facade.color : _s.Renovation.Def(House).color;

        public float Progress
        {
            get
            {
                if (_spots.Count == 0) return 0f;
                float sum = 0f;
                foreach (var s in _spots) sum += s.done ? 1f : s.amount;
                float p = sum / _spots.Count;
                return Current == Job.Paint ? Mathf.Clamp01(p / PaintEnough) : p;
            }
        }

        static Job[] JobsFor(int phase) => phase switch
        {
            0 => new[] { Job.Scrub, Job.Hammer },
            1 => new[] { Job.Paint },
            _ => new[] { Job.Decorate }
        };

        void StartJob()
        {
            Clear();
            var jobs = JobsFor(House.renovation.phase);
            Current = jobs[Mathf.Clamp(House.renovation.workStage, 0, jobs.Length - 1)];
            _root = new GameObject("RenovationWork").transform;
            _root.SetParent(transform, false);

            switch (Current)
            {
                case Job.Scrub:
                    foreach (var p in WallPoints(3, 2, 0.62f, 0.16f, 0.44f, 0.18f))
                        AddSpot(p, "Dirt", new Vector2(1.5f, 1.5f) * UnityEngine.Random.Range(0.85f, 1.15f), UnityEngine.Random.Range(0f, 360f));
                    CreateTool("Sponge", 1.1f, Color.white);
                    break;
                case Job.Hammer:
                    foreach (var p in WallPoints(2, 1, 0.45f, 0.3f, 0.3f, 0.12f))
                    {
                        float side = UnityEngine.Random.value < 0.5f ? -1f : 1f;
                        var spot = AddSpot(p, "Plank", new Vector2(1.25f, 1.25f), side * UnityEngine.Random.Range(14f, 24f));
                        spot.extra = CreateQuad("Nail", 2981, out spot.extraMat);
                    }
                    CreateTool("Hammer", 1.4f, Color.white);
                    break;
                case Job.Paint:
                    foreach (var p in WallPoints(4, 3, 0.72f, 0.12f, 0.46f, 0.06f))
                    {
                        var spot = AddSpot(p, "Paint", new Vector2(1.5f, 1.5f), UnityEngine.Random.Range(0f, 360f));
                        spot.mainMat.color = new Color(1f, 1f, 1f, 0.28f); // svag antydan om var det ska målas
                    }
                    CreateTool("Roller", 1.3f, PaintColor);
                    break;
                case Job.Decorate:
                    foreach (var p in WallPoints(3, 1, 0.68f, 0.1f, 0.1f, 0.08f)) AddSpot(p, "Ring", new Vector2(0.9f, 0.9f), 0f);
                    break;
            }
            Version++;
        }

        void Clear()
        {
            _advanceAt = 0f;
            _pressing = false;
            foreach (var s in _spots)
            {
                if (s.mainMat != null) Destroy(s.mainMat);
                if (s.extraMat != null) Destroy(s.extraMat);
            }
            _spots.Clear();
            if (_toolMat != null) Destroy(_toolMat);
            _toolMat = null;
            _tool = null;
            if (_root != null) Destroy(_root.gameObject);
            _root = null;
        }

        // ---------- Kamera ----------

        /// <summary>Var kameran ska titta och hur nära, för att hela huset ska synas ovanför rutan längst ner.</summary>
        public void CameraFrame(out Vector3 ground, out float size)
        {
            var b = HouseBounds();
            var forward = _cam.transform.forward;
            var aim = new Vector3(b.center.x, b.min.y + b.size.y * 0.15f, b.center.z);
            ground = aim + forward * (aim.y / Mathf.Max(0.01f, -forward.y));
            float diagonal = new Vector2(b.size.x, b.size.z).magnitude;
            size = Mathf.Max(0.64f * (b.size.y * 0.87f + diagonal * 0.5f), 0.6f * diagonal / Mathf.Max(0.1f, _cam.aspect));
        }

        Bounds HouseBounds()
        {
            if (_world.TryGetView(House.instanceId, out var view) && view.TryGetComponent<Collider>(out var col)) return col.bounds;
            var def = _s.World.Def(House);
            var center = _s.World.CellToWorld(def, House.x, House.y, House.rotation);
            var cells = PlotGrid.Rotated(def.footprint, House.rotation);
            return new Bounds(center + Vector3.up * 2f, new Vector3(cells.x * PlotGrid.CellSize, 4f, cells.y * PlotGrid.CellSize));
        }

        /// <summary>Punkter på de två väggar som kameran ser. spread = hur nära hörnen (0..1), low/high = andel av husets höjd, jitter = slumpad förskjutning i meter.</summary>
        List<Vector3> WallPoints(int columns, int rows, float spread, float low, float high, float jitter)
        {
            var b = HouseBounds();
            var forward = _cam.transform.forward;
            float hx = b.extents.x * 0.78f, hz = b.extents.z * 0.78f;
            float sx = forward.x > 0f ? -1f : 1f, sz = forward.z > 0f ? -1f : 1f;
            var result = new List<Vector3>();
            for (int wall = 0; wall < 2; wall++)
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < columns; c++)
                    {
                        float u = columns == 1 ? 0f : Mathf.Lerp(-spread, spread, c / (columns - 1f));
                        float v = rows == 1 ? low : Mathf.Lerp(low, high, r / (rows - 1f));
                        float along = u * (wall == 0 ? hx : hz) + UnityEngine.Random.Range(-jitter, jitter);
                        float y = b.min.y + v * b.size.y + UnityEngine.Random.Range(-jitter, jitter);
                        var p = wall == 0
                            ? new Vector3(b.center.x + along, y, b.center.z + sz * hz)
                            : new Vector3(b.center.x + sx * hx, y, b.center.z + along);
                        result.Add(p - forward * TowardCamera);
                    }
            return result;
        }

        // ---------- Fingret ----------

        /// <summary>Anropas varje bildruta av WorldInteraction medan arbetet pågår.</summary>
        public void HandlePointer(Vector2 pos, bool pressedNow, bool held, bool overUi)
        {
            if (!Active || _cam == null) return;
            if (pressedNow)
            {
                _pressing = !overUi;
                _lastPos = pos;
            }
            if (!held) _pressing = false;
            if (!_pressing || _advanceAt > 0f) return;

            if (pressedNow) _toolSwing = 1f;
            _toolUntil = Time.unscaledTime + 0.25f;
            PlaceTool(pos);

            float ppu = Screen.height / (2f * _cam.orthographicSize); // pixlar per meter
            switch (Current)
            {
                case Job.Scrub: Scrub(pos, ppu); break;
                case Job.Hammer: if (pressedNow) Hammer(pos, ppu); break;
                case Job.Paint: PaintWalls(pos, ppu); break;
                case Job.Decorate: Decorate(pos, ppu); break;
            }
            _lastPos = pos;
            if (Progress >= 0.999f) CompleteJob();
        }

        void Scrub(Vector2 pos, float ppu)
        {
            const float radius = 0.8f;
            float moved = (pos - _lastPos).magnitude / ppu;
            if (moved <= 0f) return;
            foreach (var s in _spots)
            {
                if (s.done || DistanceToPath(s.pos, pos) > radius * ppu) continue;
                s.amount = Mathf.Clamp01(s.amount + moved / (radius * ScrubDistance));
                s.mainMat.color = new Color(1f, 1f, 1f, 1f - s.amount * 0.85f);
                Fx(s.pos, Bubble1, Bubble2, 5, 0.12f);
                if (s.amount < 1f) continue;
                Finish(s);
                s.main.gameObject.SetActive(false);
                Burst(s.pos, Bubble1, Bubble2, 14);
            }
        }

        void Hammer(Vector2 pos, float ppu)
        {
            var s = Nearest(pos, 1.1f * ppu);
            if (s == null) return;
            s.amount = Mathf.Min(1f, s.amount + 1f / HitsPerPlank);
            s.punch = 1f;
            Burst(s.pos, Spark1, Spark2, 8);
            if (s.amount > 0.99f) Finish(s);
        }

        void PaintWalls(Vector2 pos, float ppu)
        {
            foreach (var s in _spots)
            {
                if (s.done || DistanceToPath(s.pos, pos) > 0.55f * ppu) continue;
                Finish(s);
                s.shown = 0f;
                s.mainMat.color = PaintColor;
                Fx(s.pos, PaintColor, Color.white, 6, 0.06f);
            }
        }

        void Decorate(Vector2 pos, float ppu)
        {
            for (int i = 0; i < _spots.Count; i++)
            {
                var s = _spots[i];
                if (s.done || DistanceToPath(s.pos, pos) > 0.6f * ppu) continue;
                Finish(s);
                s.shown = 0f;
                s.size = new Vector2(1.1f, 1.1f);
                s.mainMat.mainTexture = Texture("Flower");
                s.mainMat.color = FlowerTints[i % FlowerTints.Length];
                Burst(s.pos, new Color(0.5f, 0.85f, 0.4f), FlowerTints[i % FlowerTints.Length], 12);
            }
        }

        static void Finish(Spot s)
        {
            s.done = true;
            s.amount = 1f;
            s.punch = 1f;
        }

        void CompleteJob()
        {
            if (_advanceAt > 0f) return;
            _advanceAt = Time.unscaledTime + 0.7f;
            foreach (var s in _spots)
            {
                if (s.done) continue;
                Finish(s);
                if (Current == Job.Paint) { s.shown = 0f; s.mainMat.color = PaintColor; }
            }
            var b = HouseBounds();
            Burst(b.center - _cam.transform.forward * TowardCamera, Spark1, Color.white, 40, 3.5f, 1.2f);
        }

        void Advance()
        {
            _advanceAt = 0f;
            if (House.renovation.workStage + 1 < JobsFor(House.renovation.phase).Length)
            {
                House.renovation.workStage++;
                StartJob();
                return;
            }
            var house = House;
            var facade = Facade;
            bool painted = Current == Job.Paint;
            var done = _finished;
            Stop();
            if (painted) _s.Renovation.ChooseFacade(house, facade);
            _s.Renovation.FinishWork(house, byHand: true);
            done?.Invoke();
        }

        // ---------- Rörelse ----------

        void Update()
        {
            if (!Active) return;
            if (_cam == null || !_s.Renovation.NeedsWork(House))
            {
                // Någon annan gjorde klart arbetet ("Låt hantverkarna göra det").
                var done = _finished;
                Stop();
                done?.Invoke();
                return;
            }
            if (_advanceAt > 0f && Time.unscaledTime >= _advanceAt)
            {
                Advance();
                return;
            }

            float dt = Time.unscaledDeltaTime;
            var face = _cam.transform.rotation;
            for (int i = 0; i < _spots.Count; i++)
            {
                var s = _spots[i];
                s.punch = Mathf.Max(0f, s.punch - dt / 0.3f);
                s.shown = Mathf.Min(1f, s.shown + dt / 0.3f);
                float x = s.shown - 1f;
                float pop = 1f + 2.2f * x * x * x + 1.2f * x * x; // växer lite förbi och landar
                float wave = Mathf.Sin((1f - s.punch) * Mathf.PI * 2.5f) * s.punch * 0.22f;
                float pulse = Current == Job.Decorate && !s.done ? 1f + 0.12f * Mathf.Sin(Time.unscaledTime * 5f + i) : 1f;
                // Brädan rätas upp ett steg för varje slag.
                float tilt = Current == Job.Hammer ? s.tilt * (1f - s.amount) : s.tilt;
                s.main.SetPositionAndRotation(s.pos, face * Quaternion.Euler(0f, 0f, tilt));
                s.main.localScale = new Vector3(s.size.x * (1f + wave), s.size.y * (1f - wave), 1f) * (Mathf.Max(0f, pop) * pulse);
                if (s.extra != null)
                {
                    // Spiken sjunker in: från stor och uppåt till liten och mitt på brädan.
                    s.extra.SetPositionAndRotation(s.pos + _cam.transform.up * (0.22f * (1f - s.amount)), face);
                    s.extra.localScale = Vector3.one * Mathf.Lerp(0.5f, 0.24f, s.amount);
                }
            }

            if (_tool != null)
            {
                _toolSwing = Mathf.Max(0f, _toolSwing - dt / 0.18f);
                _tool.gameObject.SetActive(Time.unscaledTime < _toolUntil);
                float angle = Current == Job.Hammer ? 50f * _toolSwing : Mathf.Sin(Time.unscaledTime * 18f) * 5f;
                _tool.rotation = face * Quaternion.Euler(0f, 0f, angle);
            }
        }

        void PlaceTool(Vector2 pos)
        {
            if (_tool == null) return;
            float depth = _cam.WorldToScreenPoint(_spots[0].pos).z;
            // Lite ovanför och till höger, så att fingret inte täcker verktyget.
            _tool.position = _cam.ScreenToWorldPoint(new Vector3(pos.x, pos.y, depth)) +
                             (_cam.transform.right + _cam.transform.up) * 0.45f;
        }

        // ---------- Hjälpare ----------

        Spot Nearest(Vector2 pos, float maxPixels)
        {
            Spot best = null;
            float bestDist = maxPixels;
            foreach (var s in _spots)
            {
                if (s.done) continue;
                float d = Vector2.Distance(_cam.WorldToScreenPoint(s.pos), pos);
                if (d <= bestDist) { bestDist = d; best = s; }
            }
            return best;
        }

        /// <summary>Avstånd i pixlar till fingrets väg sedan förra bildrutan, så att snabba drag inte hoppar över fläckar.</summary>
        float DistanceToPath(Vector3 world, Vector2 to)
        {
            Vector2 p = _cam.WorldToScreenPoint(world);
            var line = to - _lastPos;
            float t = line.sqrMagnitude > 0.01f ? Mathf.Clamp01(Vector2.Dot(p - _lastPos, line) / line.sqrMagnitude) : 1f;
            return Vector2.Distance(p, _lastPos + line * t);
        }

        void Fx(Vector3 pos, Color a, Color b, int count, float interval)
        {
            if (Time.unscaledTime < _nextFx) return;
            _nextFx = Time.unscaledTime + interval;
            Burst(pos, a, b, count);
        }

        void Burst(Vector3 pos, Color a, Color b, int count, float speed = 1.6f, float radius = 0.3f)
        {
            if (_juice != null)
                _juice.Burst(pos - _cam.transform.forward * 0.5f, a, b, count, speed, 0.4f, 0.2f, 0.6f, radius);
        }

        Spot AddSpot(Vector3 pos, string texture, Vector2 size, float tilt)
        {
            var spot = new Spot { pos = pos, size = size, tilt = tilt };
            spot.main = CreateQuad(texture, 2980, out spot.mainMat);
            spot.main.localScale = Vector3.zero;
            _spots.Add(spot);
            return spot;
        }

        void CreateTool(string texture, float size, Color color)
        {
            _tool = CreateQuad(texture, 3010, out _toolMat);
            _tool.localScale = Vector3.one * size;
            _toolMat.color = color;
            _tool.gameObject.SetActive(false);
        }

        Transform CreateQuad(string texture, int queue, out Material material)
        {
            var go = new GameObject(texture);
            go.transform.SetParent(_root, false);
            go.AddComponent<MeshFilter>().sharedMesh = Quad();
            var template = _juice != null ? _juice.particleMaterial : null;
            material = template != null ? new Material(template) : new Material(Shader.Find("Sprites/Default"));
            material.mainTexture = Texture(texture);
            material.color = Color.white;
            material.renderQueue = queue;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go.transform;
        }

        Mesh Quad()
        {
            if (_quad != null) return _quad;
            _quad = new Mesh { name = "WorkQuad" };
            _quad.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(-0.5f, 0.5f), new Vector3(0.5f, 0.5f)
            };
            _quad.uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one };
            _quad.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            _quad.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            _quad.triangles = new[] { 0, 3, 1, 3, 0, 2 };
            return _quad;
        }

        // ---------- Bilder ----------

        Texture2D Texture(string id)
        {
            if (_textures.TryGetValue(id, out var tex)) return tex;
            tex = Resources.Load<Texture2D>("Work/T_Work_" + id);
            if (tex == null)
            {
                const int n = 128;
                tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = id, wrapMode = TextureWrapMode.Clamp };
                var pixels = new Color[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                        pixels[y * n + x] = Draw(id, new Vector2((x + 0.5f) / n - 0.5f, (y + 0.5f) / n - 0.5f));
                tex.SetPixels(pixels);
                tex.Apply(false, true);
                _ownTextures.Add(tex);
            }
            _textures[id] = tex;
            return tex;
        }

        /// <summary>Enkla platshållarbilder. p går från -0.5 till 0.5 åt båda hållen.</summary>
        static Color Draw(string id, Vector2 p)
        {
            float r = p.magnitude;
            float angle = Mathf.Atan2(p.y, p.x);
            switch (id)
            {
                case "Dirt":
                {
                    float edge = 0.36f + 0.05f * Mathf.Sin(angle * 5f) + 0.03f * Mathf.Sin(angle * 9f + 1f);
                    float shade = 0.75f + 0.5f * Mathf.PerlinNoise(p.x * 9f + 5f, p.y * 9f + 5f);
                    return Fill(new Color(0.4f * shade, 0.33f * shade, 0.25f * shade), (edge - r) / 0.08f, 0.88f);
                }
                case "Paint":
                    return Fill(Color.white, (0.42f + 0.025f * Mathf.Sin(angle * 7f) - r) / 0.06f, 0.95f);
                case "Ring":
                    return Fill(new Color(1f, 0.95f, 0.6f), (0.07f - Mathf.Abs(r - 0.36f)) / 0.03f);
                case "Nail":
                {
                    float light = Mathf.Clamp01(1f - (p - new Vector2(-0.12f, 0.14f)).magnitude * 2.2f);
                    return Fill(Color.Lerp(new Color(0.42f, 0.44f, 0.5f), Color.white, light), (0.44f - r) / 0.03f);
                }
                case "Plank":
                {
                    float grain = 0.88f + 0.12f * Mathf.Sin(p.y * 90f + Mathf.Sin(p.x * 9f) * 2f);
                    float d = Box(p, new Vector2(0.47f, 0.14f), 0.03f);
                    var wood = new Color(0.78f * grain, 0.56f * grain, 0.35f * grain);
                    return Fill(d > -0.02f ? wood * 0.7f : wood, -d / 0.01f);
                }
                case "Flower":
                {
                    if (r < 0.13f) return new Color(1f, 0.8f, 0.3f);
                    float petal = 0.3f + 0.14f * Mathf.Cos(angle * 5f);
                    return Fill(Color.white * (0.85f + 0.15f * Mathf.Clamp01(r / 0.3f)), (petal - r) / 0.02f);
                }
                case "Sponge":
                {
                    float d = Box(p, new Vector2(0.42f, 0.27f), 0.1f);
                    bool hole = Mathf.PerlinNoise(p.x * 16f + 3f, p.y * 16f + 7f) > 0.7f;
                    return Fill(hole ? new Color(0.9f, 0.68f, 0.2f) : new Color(1f, 0.84f, 0.35f), -d / 0.015f);
                }
                case "Hammer":
                {
                    float head = Box(p - new Vector2(-0.05f, 0.27f), new Vector2(0.3f, 0.11f), 0.04f);
                    float handle = Box(p - new Vector2(0f, -0.13f), new Vector2(0.055f, 0.33f), 0.03f);
                    return head < 0f ? Fill(new Color(0.48f, 0.52f, 0.6f), -head / 0.01f)
                                     : Fill(new Color(0.76f, 0.5f, 0.3f), -handle / 0.01f);
                }
                case "Roller":
                {
                    float roll = Box(p - new Vector2(0f, 0.25f), new Vector2(0.4f, 0.13f), 0.06f);
                    float handle = Box(p - new Vector2(0f, -0.2f), new Vector2(0.05f, 0.27f), 0.03f);
                    return roll < 0f ? Fill(Color.white, -roll / 0.01f) : Fill(new Color(0.6f, 0.6f, 0.62f), -handle / 0.01f);
                }
                default: return Color.clear;
            }
        }

        static Color Fill(Color c, float coverage, float opacity = 1f)
        {
            c.a = Mathf.Clamp01(coverage) * opacity;
            return c;
        }

        /// <summary>Avstånd till en rundad rektangel. Negativt = innanför.</summary>
        static float Box(Vector2 p, Vector2 half, float round)
        {
            var q = new Vector2(Mathf.Abs(p.x) - half.x + round, Mathf.Abs(p.y) - half.y + round);
            return new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - round;
        }
    }
}
