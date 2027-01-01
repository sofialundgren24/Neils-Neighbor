using System;
using System.Collections.Generic;
using System.Linq;
using NG.Core;
using NG.Data;
using NG.Game;
using NG.State;
using NG.World;
using UnityEngine;

namespace NG.UI
{
    /// <summary>
    /// PLATSHÅLLAR-UI (Unity IMGUI) så att hela spelloopen går att spela redan nu.
    /// Det ska bytas mot riktigt UI senare (UI Toolkit med egen grafik), men det nya UI:t anropar
    /// exakt samma metoder i GameSession – ingen spellogik bor här.
    ///
    /// Innehåll: toppfält (nivå, XP, mynt, diamanter), byggmeny, panel för markerat objekt/område,
    /// bubblor över objekt (timers, Skörda, Hämta), lager, beställningar, nivå-upp-ruta, meddelanden och debug.
    /// </summary>
    public class GameHud : MonoBehaviour
    {
        enum Window { None, Shop, Storage, Orders, Debug }

        static (string label, PlaceableCategory[] cats)[] ShopTabs => new (string label, PlaceableCategory[] cats)[]
        {
            (Loc.T("Byggnader"), new[] { PlaceableCategory.Production, PlaceableCategory.House }),
            (Loc.T("Växter"), new[] { PlaceableCategory.Plant }),
            (Loc.T("Träd & buskar"), new[] { PlaceableCategory.Tree, PlaceableCategory.Hedge }),
            (Loc.T("Dekor"), new[] { PlaceableCategory.Decor, PlaceableCategory.Water }),
            (Loc.T("Staket"), new[] { PlaceableCategory.Fence }),
            (Loc.T("Mark"), new[] { PlaceableCategory.Path })
        };

        static readonly Color[] PaintColors =
        {
            new Color(0.56f, 0.83f, 1f), new Color(1f, 0.71f, 0.64f), new Color(1f, 0.89f, 0.48f),
            new Color(0.64f, 0.88f, 0.6f), new Color(0.78f, 0.62f, 1f), new Color(1f, 1f, 1f)
        };

        GameSession _s;
        WorldInteraction _interaction;
        WorldView _world;
        GameBootstrap _bootstrap;
        Camera _cam;

        Window _window;
        int _shopTab;
        Vector2 _scroll;
        readonly List<(string text, float until)> _toasts = new List<(string, float)>();
        readonly Queue<int> _levelUps = new Queue<int>();

        bool _showDaily;
        Vector2 _questScroll;
        Rect _buildRect, _ordersRect, _storageRect;

        float _scale = 1f;
        GUIStyle _box, _label, _small, _title, _button, _bigButton, _bubble, _portrait;
        Texture2D _white;

        public void Bind(GameSession session, WorldInteraction interaction, WorldView world)
        {
            _s = session;
            _interaction = interaction;
            _world = world;
            _bootstrap = GetComponent<GameBootstrap>();
            _cam = Camera.main;
            EventBus.Subscribe<GameMessage>(OnMessage);
            EventBus.Subscribe<LevelUp>(OnLevelUp);
        }

        void OnDestroy()
        {
            EventBus.Unsubscribe<GameMessage>(OnMessage);
            EventBus.Unsubscribe<LevelUp>(OnLevelUp);
        }

        void OnMessage(GameMessage m) => Toast(m.Text);
        void OnLevelUp(LevelUp e) => _levelUps.Enqueue(e.NewLevel);

        void Toast(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _toasts.Add((text, Time.unscaledTime + 2.5f));
        }

        void Report(Result r)
        {
            if (!r.Ok) Toast(r.Reason);
        }

        // ---------- Rita ----------

        void OnGUI()
        {
            bool repaint = Event.current.type == EventType.Repaint;
            if (repaint) InputGate.BeginUiFrame();

            EnsureStyles();
            _scale = Mathf.Clamp(Screen.height / 720f, 0.75f, 3f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(_scale, _scale, 1f));
            float w = Screen.width / _scale;
            float h = Screen.height / _scale;

            if (_s == null)
            {
                GUI.Label(new Rect(w * 0.5f - 150, h * 0.5f - 20, 300, 40), Loc.T("Laddar ..."), _title);
                if (repaint) InputGate.EndUiFrame();
                return;
            }

            var intro = _levelUps.Count == 0 ? _s.Quests.NextUnseenIntro() : null;
            InputGate.ModalOpen = _levelUps.Count > 0 || intro != null || _showDaily;

            DrawBubbles();
            DrawTopBar(w);

            if (_interaction.CurrentMode == WorldInteraction.Mode.Placing) DrawPlacingBar(w, h);
            else
            {
                DrawBottomButtons(h);
                if (_window == Window.None) DrawQuests(h);
                if (_interaction.SelectedId != null) DrawSelection(w);
                else if (_interaction.SelectedExpansion != null) DrawExpansion(w, _interaction.SelectedExpansion);
                DrawFocusPointer();
            }

            switch (_window)
            {
                case Window.Shop: DrawShop(w, h); break;
                case Window.Storage: DrawStorage(w, h); break;
                case Window.Orders: DrawOrders(w, h); break;
                case Window.Debug: DrawDebug(w, h); break;
            }

            DrawToasts(w);
            if (_levelUps.Count > 0) DrawLevelUp(w, h);
            else if (intro != null) DrawIntro(w, h, intro);
            else if (_showDaily) DrawDaily(w, h);

            if (repaint) InputGate.EndUiFrame();
        }

        /// <summary>Rutor som blockerar tryck mot världen. Rect i UI-koordinater (före skalning).</summary>
        void Block(Rect r)
        {
            if (Event.current.type != EventType.Repaint) return;
            InputGate.AddGuiRect(new Rect(r.x * _scale, r.y * _scale, r.width * _scale, r.height * _scale));
        }

        void Panel(Rect r)
        {
            GUI.Box(r, GUIContent.none, _box);
            Block(r);
        }

        void DrawTopBar(float w)
        {
            var bar = new Rect(8, 8, w - 16, 52);
            Panel(bar);
            var p = _s.Progression;
            GUI.Label(new Rect(20, 12, 90, 44), Loc.F("Nivå {0}", p.Level), _title);
            var xpRect = new Rect(110, 24, 180, 20);
            DrawBar(xpRect, p.LevelProgress, new Color(0.45f, 0.8f, 1f));
            GUI.Label(xpRect, Loc.F("{0} / {1} XP", p.Xp, p.XpToNext), _small);

            GUI.Label(new Rect(310, 12, 160, 44), $"Mynt: {_s.Wallet.Get(CurrencyType.Coins):N0}", _label);
            GUI.Label(new Rect(470, 12, 170, 44), $"Diamanter: {_s.Wallet.Get(CurrencyType.Gems):N0}", _label);

            float x = w - 16;
            x -= 90; if (GUI.Button(new Rect(x, 14, 82, 40), Loc.T("Debug"), _button)) Toggle(Window.Debug);
            x -= 150; _ordersRect = new Rect(x, 14, 142, 40);
            if (GUI.Button(_ordersRect, Loc.F("Beställningar ({0})", _s.Orders.Orders.Count), _button)) Toggle(Window.Orders);
            x -= 90; _storageRect = new Rect(x, 14, 82, 40);
            if (GUI.Button(_storageRect, Loc.T("Lager"), _button)) Toggle(Window.Storage);
            if (_s.Daily.CanClaim)
            {
                x -= 110;
                GUI.backgroundColor = new Color(1f, 0.85f, 0.3f);
                if (GUI.Button(new Rect(x, 14, 102, 40), Loc.T("Dagens gåva"), _button)) _showDaily = true;
                GUI.backgroundColor = Color.white;
            }
        }

        // ---------- Uppdrag och tutorial ----------

        void DrawQuests(float h)
        {
            var quests = _s.Quests.Active;
            if (quests.Count == 0) return;
            float height = Mathf.Min(h - 180, 24 + quests.Count * 132);
            var r = new Rect(12, 70, 300, height);
            Panel(r);
            GUILayout.BeginArea(new Rect(r.x + 8, r.y + 6, r.width - 16, r.height - 12));
            _questScroll = GUILayout.BeginScrollView(_questScroll);
            foreach (var q in quests.ToList())
            {
                var def = _s.Quests.Def(q);
                if (def == null) continue;
                GUILayout.BeginVertical(_box);
                var nb = def.neighbor;
                if (nb != null)
                {
                    GUI.color = nb.color;
                    GUILayout.Label(nb.DisplayName, _small);
                    GUI.color = Color.white;
                }
                GUILayout.Label($"<b>{def.DisplayName}</b>", _label);
                for (int i = 0; i < def.objectives.Length; i++)
                    GUILayout.Label("• " + _s.Quests.Describe(q, i), _small);
                if (_s.Quests.IsComplete(q))
                {
                    string reward = Loc.F("{0} mynt", def.rewardCoins) + (def.rewardGems > 0 ? Loc.F(", {0} diamanter", def.rewardGems) : "") + Loc.F(", {0} XP", def.rewardXp);
                    GUI.backgroundColor = new Color(0.6f, 1f, 0.6f);
                    if (GUILayout.Button(Loc.F("Hämta belöning ({0})", reward), _button)) Report(_s.Quests.Claim(q));
                    GUI.backgroundColor = Color.white;
                }
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        /// <summary>Tutorial: en pulserande "Här!"-bubbla på det som det första uppdraget handlar om.</summary>
        void DrawFocusPointer()
        {
            var q = _s.Quests.CurrentFocus();
            string focus = _s.Quests.Def(q)?.focus;
            if (string.IsNullOrEmpty(focus) || _window != Window.None) return;

            float pulse = 1f + Mathf.Sin(Time.unscaledTime * 6f) * 0.08f;
            Rect target;
            if (focus == "ui:build") target = _buildRect;
            else if (focus == "ui:orders") target = _ordersRect;
            else if (focus == "ui:storage") target = _storageRect;
            else
            {
                var o = _s.World.Objects.FirstOrDefault(x => x.definitionId == focus);
                if (o == null || _interaction.SelectedId == o.instanceId || _cam == null) return;
                if (!_world.TryGetTop(o.instanceId, out var top)) return;
                var sp = _cam.WorldToScreenPoint(top + Vector3.up * 1.2f);
                if (sp.z < 0) return;
                target = new Rect(sp.x / _scale - 40, (Screen.height - sp.y) / _scale - 40, 80, 40);
            }
            if (target.width <= 0) return;
            var size = new Vector2(90, 36) * pulse;
            var r = new Rect(target.center.x - size.x * 0.5f, target.y - size.y - 6, size.x, size.y);
            if (r.y < 4) r.y = target.yMax + 6; // knappar i toppfältet: peka underifrån
            GUI.backgroundColor = new Color(1f, 0.85f, 0.3f);
            GUI.Label(r, Loc.T("Här!"), _bubble);
            GUI.backgroundColor = Color.white;
        }

        void DrawIntro(float w, float h, QuestProgress q)
        {
            var def = _s.Quests.Def(q);
            var dim = new Rect(0, 0, w, h);
            GUI.color = new Color(0, 0, 0, 0.35f);
            GUI.DrawTexture(dim, _white);
            GUI.color = Color.white;
            Block(dim);

            var r = new Rect(w * 0.5f - 300, h - 300, 600, 260);
            GUI.Box(r, GUIContent.none, _box);
            var nb = def.neighbor;
            // Platshållarporträtt: färgad ruta med initial.
            var portrait = new Rect(r.x + 16, r.y + 16, 110, 130);
            GUI.color = nb != null ? nb.color : Color.gray;
            GUI.DrawTexture(portrait, _white);
            GUI.color = Color.white;
            GUI.Label(portrait, nb != null && nb.DisplayName.Length > 0 ? nb.DisplayName.Substring(0, 1) : "?", _portrait);

            GUILayout.BeginArea(new Rect(r.x + 140, r.y + 14, r.width - 156, r.height - 28));
            GUILayout.Label(nb != null ? nb.DisplayName : Loc.T("Granne"), _title);
            GUILayout.Label($"<b>{def.DisplayName}</b>", _label);
            GUILayout.Label(def.intro, _label);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(Loc.T("Okej!"), _bigButton, GUILayout.Height(48))) _s.Quests.MarkIntroSeen(q);
            GUILayout.EndArea();
        }

        void DrawDaily(float w, float h)
        {
            var dim = new Rect(0, 0, w, h);
            GUI.color = new Color(0, 0, 0, 0.45f);
            GUI.DrawTexture(dim, _white);
            GUI.color = Color.white;
            Block(dim);

            var r = CenterRect(w, h, 620, 300);
            GUI.Box(r, GUIContent.none, _box);
            GUILayout.BeginArea(new Rect(r.x + 16, r.y + 12, r.width - 32, r.height - 24));
            GUILayout.Label(Loc.T("Dagens gåva"), _title);
            int today = _s.Daily.NextDay;
            GUILayout.BeginHorizontal();
            for (int day = 1; day <= 7; day++)
            {
                GUI.color = day == today ? new Color(1f, 0.85f, 0.3f) : day < today ? new Color(0.6f, 0.6f, 0.6f) : Color.white;
                string gems = _s.Daily.GemsFor(day) > 0 ? Loc.F("\n+{0} dia", _s.Daily.GemsFor(day)) : "";
                GUILayout.Box(Loc.F("Dag {0}\n{1} mynt{2}", day, _s.Daily.CoinsFor(day), gems), _button, GUILayout.Width(76), GUILayout.Height(90));
            }
            GUI.color = Color.white;
            GUILayout.EndHorizontal();
            GUILayout.Label(Loc.T("Kom tillbaka varje dag för större gåvor. Missar du en dag börjar det om."), _small);
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            GUI.enabled = _s.Daily.CanClaim;
            if (GUILayout.Button(Loc.T("Hämta"), _bigButton, GUILayout.Height(48))) { Report(_s.Daily.Claim()); _showDaily = false; }
            GUI.enabled = true;
            if (GUILayout.Button(Loc.T("Senare"), _button, GUILayout.Width(120), GUILayout.Height(48))) _showDaily = false;
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        void Toggle(Window win) => _window = _window == win ? Window.None : win;

        void DrawBottomButtons(float h)
        {
            var r = new Rect(12, h - 84, 150, 72);
            _buildRect = r;
            Block(r);
            if (GUI.Button(r, Loc.T("Bygg"), _bigButton)) Toggle(Window.Shop);
        }

        // ---------- Byggmeny ----------

        void DrawShop(float w, float h)
        {
            var r = new Rect(12, h - 470, Mathf.Min(720, w - 24), 376);
            Panel(r);
            GUI.Label(new Rect(r.x + 14, r.y + 6, 300, 30), Loc.T("Bygg"), _title);
            if (GUI.Button(new Rect(r.xMax - 46, r.y + 8, 36, 30), "X", _button)) _window = Window.None;

            float tabW = (r.width - 28) / ShopTabs.Length;
            for (int i = 0; i < ShopTabs.Length; i++)
            {
                var tr = new Rect(r.x + 14 + i * tabW, r.y + 42, tabW - 4, 32);
                GUI.color = i == _shopTab ? Color.white : new Color(1f, 1f, 1f, 0.6f);
                if (GUI.Button(tr, ShopTabs[i].label, _button)) { _shopTab = i; _scroll = Vector2.zero; }
            }
            GUI.color = Color.white;

            var cats = ShopTabs[_shopTab].cats;
            var items = _s.Content.AllOf<PlaceableDefinition>()
                .Where(d => d.inShop && cats.Contains(d.category))
                .OrderBy(d => d.unlockLevel).ThenBy(d => d.DisplayName)
                .ToList();

            const float itemW = 160, itemH = 96;
            var view = new Rect(r.x + 10, r.y + 82, r.width - 20, r.height - 92);
            int perRow = Mathf.Max(1, Mathf.FloorToInt((view.width - 20) / (itemW + 8)));
            int rows = Mathf.CeilToInt(items.Count / (float)perRow);
            var content = new Rect(0, 0, view.width - 20, rows * (itemH + 8));
            _scroll = GUI.BeginScrollView(view, _scroll, content);
            for (int i = 0; i < items.Count; i++)
            {
                var d = items[i];
                var ir = new Rect((i % perRow) * (itemW + 8), (i / perRow) * (itemH + 8), itemW, itemH);
                bool unlocked = _s.Progression.IsUnlocked(d);
                bool canBuy = _s.World.CanBuy(d, out var reason);
                string text = unlocked
                    ? $"<b>{d.DisplayName}</b>\n{WalletService.Format(d.cost)}" + (d.buildTimeSec > 0 ? $"\n{Fmt.Duration(d.buildTimeSec)}" : "")
                    : Loc.F("<b>{0}</b>\nNivå {1}", d.DisplayName, d.unlockLevel);
                GUI.enabled = canBuy;
                if (GUI.Button(ir, text, _button))
                {
                    _window = Window.None;
                    _interaction.BeginPlace(d);
                }
                GUI.enabled = true;
            }
            GUI.EndScrollView();
        }

        void DrawPlacingBar(float w, float h)
        {
            var def = _interaction.PlacingDef;
            var r = new Rect(w * 0.5f - 300, h - 120, 600, 108);
            Panel(r);
            string what = _interaction.MovingId != null ? Loc.F("Flytta {0}", def.DisplayName) : $"{def.DisplayName} – {WalletService.Format(def.cost)}";
            GUI.Label(new Rect(r.x + 14, r.y + 6, r.width - 28, 28), what, _label);
            string hint = _interaction.PlacementValid ? Loc.T("Dra objektet eller tryck där det ska stå.") : _interaction.PlacementReason;
            GUI.Label(new Rect(r.x + 14, r.y + 32, r.width - 28, 24), hint, _small);

            float bw = (r.width - 40) / 3f;
            GUI.enabled = _interaction.PlacementValid;
            if (GUI.Button(new Rect(r.x + 10, r.y + 58, bw, 42), Loc.T("Bekräfta"), _button)) _interaction.Confirm();
            GUI.enabled = true;
            if (GUI.Button(new Rect(r.x + 20 + bw, r.y + 58, bw, 42), Loc.T("Rotera"), _button)) _interaction.Rotate();
            if (GUI.Button(new Rect(r.x + 30 + bw * 2, r.y + 58, bw, 42), Loc.T("Klar"), _button)) _interaction.CancelPlacing();
        }

        // ---------- Markerat objekt ----------

        void DrawSelection(float w)
        {
            var o = _s.World.Get(_interaction.SelectedId);
            var def = _s.World.Def(o);
            if (o == null || def == null) { _interaction.ClearSelection(); return; }

            var r = new Rect(w - 352, 70, 340, 470);
            Panel(r);
            GUILayout.BeginArea(new Rect(r.x + 12, r.y + 8, r.width - 24, r.height - 16));
            GUILayout.BeginHorizontal();
            GUILayout.Label(def.DisplayName, _title);
            if (GUILayout.Button("X", _button, GUILayout.Width(36))) _interaction.ClearSelection();
            GUILayout.EndHorizontal();

            if (o.build != null)
            {
                GUILayout.Label(Loc.F("Bygger ... {0} kvar", Fmt.Duration(Timers.Remaining(o.build))), _label);
                SpeedUpButton(TimeService.SpeedUpGemCost(Timers.Remaining(o.build)), () => _s.World.SpeedUpBuild(o));
            }
            else if (_s.Renovation.IsRenovatable(o)) DrawHouse(o);
            else if (def is PlantDefinition plant) DrawPlant(o, plant);
            else if (def is ProductionDefinition) DrawProduction(o);
            else if (o.decayed) GUILayout.Label(Loc.T("Grått och slitet. Renovera huset intill så får det tillbaka färgen."), _small);
            else GUILayout.Label(Loc.F("Skönhet +{0}", def.beautyScore), _small);

            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Loc.T("Flytta"), _button)) _interaction.BeginMove(o.instanceId);
            if (_s.World.CanSell(o) && GUILayout.Button(Loc.F("Sälj (+{0})", _s.World.SellValue(o)), _button)) Report(_s.World.Sell(o));
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        void DrawHouse(PlacedObjectState o)
        {
            var reno = _s.Renovation;
            int total = reno.PhaseCount(o);
            if (reno.IsComplete(o))
            {
                GUILayout.Label(Loc.T("Färdigrenoverat!"), _label);
                GUILayout.Label(Loc.T("Målarfärg:"), _small);
                GUILayout.BeginHorizontal();
                foreach (var c in PaintColors)
                {
                    GUI.backgroundColor = c;
                    if (GUILayout.Button(" ", _button, GUILayout.Width(40), GUILayout.Height(34))) Report(reno.SetPaint(o, c));
                }
                GUI.backgroundColor = Color.white;
                GUILayout.EndHorizontal();
                if (GUILayout.Button(Loc.T("Originalfärg"), _button)) Report(reno.SetPaint(o, null));
                return;
            }

            GUILayout.Label(Loc.F("Renovering: fas {0} av {1}", o.renovation.phase, total), _label);
            if (reno.IsInProgress(o))
            {
                DrawBarLayout(Timers.Progress(o.renovation.active));
                GUILayout.Label($"{Fmt.Duration(Timers.Remaining(o.renovation.active))} kvar", _small);
                SpeedUpButton(reno.SpeedUpCost(o), () => reno.SpeedUp(o));
                return;
            }

            var next = reno.NextPhase(o);
            if (next == null) return;
            if (reno.NeedsWork(o))
            {
                // Reserv-UI:t har inget arbetsläge, så här gör hantverkarna allt.
                if (GUILayout.Button(Loc.T("Låt hantverkarna göra det"), _bigButton, GUILayout.Height(54))) Report(reno.FinishWork(o, false));
                return;
            }
            GUILayout.Label(Loc.F("Nästa: {0}", Fmt.PhaseName(next.variantName)), _small);
            string cost = next.cost.amount > 0 ? $"{next.cost.amount} {WalletService.Name(next.cost.currency)}" : Loc.T("Gratis");
            string mats = InventoryService.Format(next.materials);
            GUILayout.Label(Loc.F("Kostar {0}{1} · {2} · +{3} XP", cost, (mats.Length > 0 ? ", " + mats : ""), Fmt.Duration(next.durationSec), next.xpReward), _small);
            bool can = reno.CanStartNext(o, out var why);
            GUI.enabled = can;
            if (GUILayout.Button(Loc.T("Renovera"), _bigButton, GUILayout.Height(54))) Report(reno.StartNext(o));
            GUI.enabled = true;
            if (!can) GUILayout.Label(why, _small);
        }

        void DrawPlant(PlacedObjectState o, PlantDefinition plant)
        {
            var g = _s.Growth;
            if (o.decayed) { GUILayout.Label(Loc.T("Vissen. Renovera huset intill så kommer den tillbaka."), _small); return; }
            if (g.IsGrowing(o))
            {
                GUILayout.Label(Loc.T("Växer ..."), _label);
                DrawBarLayout(Timers.Progress(o.growth));
                GUILayout.Label($"{Fmt.Duration(Timers.Remaining(o.growth))} kvar", _small);
                SpeedUpButton(g.SpeedUpCost(o), () => g.SpeedUp(o));
            }
            else if (plant.IsHarvestable)
            {
                GUILayout.Label($"Ger {plant.harvest.amount} {plant.harvest.resource.DisplayName}", _small);
                if (GUILayout.Button(Loc.T("Skörda"), _bigButton, GUILayout.Height(54))) Report(g.Harvest(o));
            }
            else GUILayout.Label(Loc.T("I full blom."), _label);
        }

        void DrawProduction(PlacedObjectState o)
        {
            var p = _s.Production;
            var def = p.Def(o);
            if (p.ReadyCount(o) > 0 && GUILayout.Button(Loc.F("Hämta {0} färdiga", p.ReadyCount(o)), _bigButton, GUILayout.Height(48)))
                Report(p.Collect(o));

            GUILayout.Label(Loc.F("Kö {0}/{1}", o.production.queue.Count, def.queueSize), _small);
            for (int i = 0; i < o.production.queue.Count; i++)
            {
                var r = p.Recipe(o.production.queue[i]);
                string name = r != null ? r.DisplayName : o.production.queue[i];
                GUILayout.Label(i == 0 ? $"  {name}: {Fmt.Duration(p.CurrentRemaining(o))}" : $"  {name}", _small);
            }
            if (p.IsWorking(o)) SpeedUpButton(p.SpeedUpCost(o), () => p.SpeedUp(o));

            GUILayout.Label("Recept:", _label);
            foreach (var r in p.Recipes(o))
            {
                bool unlocked = _s.Progression.IsUnlocked(r);
                bool can = p.CanEnqueue(o, r, out _);
                string text = unlocked
                    ? $"{r.DisplayName}  ({InventoryService.Format(r.inputs)}) · {Fmt.Duration(r.durationSec)}"
                    : Loc.F("{0} – nivå {1}", r.DisplayName, r.unlockLevel);
                GUI.enabled = can;
                if (GUILayout.Button(text, _button)) Report(p.Enqueue(o, r));
                GUI.enabled = true;
            }
        }

        void SpeedUpButton(int gems, Func<Result> action)
        {
            string text = gems <= 0 ? Loc.T("Gör klart (gratis)") : Loc.F("Snabba på ({0} diamanter)", gems);
            if (GUILayout.Button(text, _button)) Report(action());
        }

        void DrawExpansion(float w, MapExpansion e)
        {
            var r = new Rect(w - 352, 70, 340, 200);
            Panel(r);
            GUILayout.BeginArea(new Rect(r.x + 12, r.y + 8, r.width - 24, r.height - 16));
            GUILayout.BeginHorizontal();
            GUILayout.Label(string.IsNullOrEmpty(e.name) ? Loc.T("Nytt område") : e.DisplayName, _title);
            if (GUILayout.Button("X", _button, GUILayout.Width(36))) _interaction.ClearSelection();
            GUILayout.EndHorizontal();
            GUILayout.Label(Loc.F("Kräver nivå {0} · {1:N0} mynt", e.requiredLevel, e.coinCost), _label);
            GUI.enabled = _s.Progression.Level >= e.requiredLevel && _s.Wallet.CanAfford(CurrencyType.Coins, e.coinCost);
            if (GUILayout.Button(Loc.T("Lås upp"), _bigButton, GUILayout.Height(54)))
            {
                var res = _s.World.UnlockExpansion(e);
                Report(res);
                if (res.Ok) _interaction.ClearSelection();
            }
            GUI.enabled = true;
            GUILayout.EndArea();
        }

        // ---------- Bubblor över objekt ----------

        void DrawBubbles()
        {
            if (_cam == null) _cam = Camera.main;
            if (_cam == null) return;
            foreach (var o in _s.World.Objects)
            {
                string text = null;
                Action action = null;

                if (o.build != null) text = $"Bygger {Fmt.Duration(Timers.Remaining(o.build))}";
                else if (o.renovation?.active != null) text = $"Renoverar {Fmt.Duration(Timers.Remaining(o.renovation.active))}";
                else if (_s.Production.ReadyCount(o) > 0) { text = Loc.F("Hämta ({0})", _s.Production.ReadyCount(o)); action = () => Report(_s.Production.Collect(o)); }
                else if (_s.Growth.CanHarvest(o)) { text = Loc.T("Skörda"); action = () => Report(_s.Growth.Harvest(o)); }
                else if (_s.Production.IsWorking(o)) text = Fmt.Duration(_s.Production.CurrentRemaining(o));
                else if (_s.Renovation.CanStartNext(o, out _)) { text = Loc.T("Renovera!"); action = () => _interaction.Select(o.instanceId); }
                if (text == null || !_world.TryGetTop(o.instanceId, out var top)) continue;

                var sp = _cam.WorldToScreenPoint(top + Vector3.up * 0.3f);
                if (sp.z < 0) continue;
                var gp = new Vector2(sp.x / _scale, (Screen.height - sp.y) / _scale);
                var size = _bubble.CalcSize(new GUIContent(text)) + new Vector2(16, 8);
                var r = new Rect(gp.x - size.x * 0.5f, gp.y - size.y, size.x, size.y);
                if (action != null)
                {
                    Block(r);
                    if (GUI.Button(r, text, _bubble)) action();
                }
                else GUI.Label(r, text, _bubble);
            }
        }

        // ---------- Fönster ----------

        void DrawStorage(float w, float h)
        {
            var r = CenterRect(w, h, 420, 460);
            Panel(r);
            GUILayout.BeginArea(new Rect(r.x + 14, r.y + 8, r.width - 28, r.height - 16));
            Header(Loc.T("Lager"));
            var items = _s.Inventory.All.Where(kv => kv.Value > 0).OrderBy(kv => _s.Inventory.NameOf(kv.Key)).ToList();
            if (items.Count == 0) GUILayout.Label(Loc.T("Tomt. Odla och skörda för att fylla lagret."), _small);
            _scroll = GUILayout.BeginScrollView(_scroll);
            foreach (var kv in items)
                GUILayout.Label($"{_s.Inventory.NameOf(kv.Key)}:  {kv.Value}", _label);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void DrawOrders(float w, float h)
        {
            var r = CenterRect(w, h, 520, 480);
            Panel(r);
            GUILayout.BeginArea(new Rect(r.x + 14, r.y + 8, r.width - 28, r.height - 16));
            Header(Loc.T("Beställningar"));
            if (_s.Orders.Orders.Count == 0)
                GUILayout.Label(Loc.F("Nya beställningar kommer om {0}.", Fmt.Duration(Math.Max(0, _s.State.nextOrderUnix - TimeService.UnixNow))), _small);
            foreach (var order in _s.Orders.Orders.ToList())
            {
                GUILayout.BeginVertical(_box);
                foreach (var item in order.items)
                {
                    int have = _s.Inventory.Count(item.resourceId);
                    GUI.color = have >= item.amount ? new Color(0.7f, 1f, 0.7f) : Color.white;
                    GUILayout.Label($"{_s.Inventory.NameOf(item.resourceId)}  {have}/{item.amount}", _label);
                }
                GUI.color = Color.white;
                GUILayout.Label(Loc.F("Belöning: {0} mynt, {1} XP", order.coins, order.xp), _small);
                GUILayout.BeginHorizontal();
                GUI.enabled = _s.Orders.CanFulfil(order);
                if (GUILayout.Button(Loc.T("Leverera"), _button)) Report(_s.Orders.Fulfil(order));
                GUI.enabled = true;
                if (GUILayout.Button(Loc.T("Släng"), _button, GUILayout.Width(90))) _s.Orders.Discard(order);
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
            GUILayout.EndArea();
        }

        void DrawDebug(float w, float h)
        {
            var r = CenterRect(w, h, 360, 430);
            Panel(r);
            GUILayout.BeginArea(new Rect(r.x + 14, r.y + 8, r.width - 28, r.height - 16));
            Header(Loc.T("Debug"));
            if (GUILayout.Button(Loc.T("+1 000 mynt"), _button)) _s.Wallet.Add(CurrencyType.Coins, 1000);
            if (GUILayout.Button(Loc.T("+100 diamanter"), _button)) _s.Wallet.Add(CurrencyType.Gems, 100);
            if (GUILayout.Button(Loc.T("+250 XP"), _button)) _s.Progression.AddXp(250);
            if (GUILayout.Button(Loc.T("+10 av varje vara"), _button))
                foreach (var res in _s.Content.AllOf<ResourceDefinition>()) _s.Inventory.Add(res.Id, 10);
            if (GUILayout.Button(Loc.T("Spola fram 10 min"), _button)) { TimeService.DebugSkip(TimeSpan.FromMinutes(10)); _s.Tick(); }
            if (GUILayout.Button(Loc.T("Spola fram 1 h"), _button)) { TimeService.DebugSkip(TimeSpan.FromHours(1)); _s.Tick(); }
            GUILayout.Space(8);
            GUILayout.Label(Loc.F("Grafiknivå: {0} · {1:0} FPS", DeviceTier.Current, 1f / Mathf.Max(0.0001f, Time.smoothDeltaTime)), _small);
            GUILayout.Space(8);
            if (GUILayout.Button(Loc.T("Ny sparfil (börja om)"), _button) && _bootstrap != null) _bootstrap.ResetSaveAndReload();
            GUILayout.EndArea();
        }

        void DrawLevelUp(float w, float h)
        {
            int level = _levelUps.Peek();
            var dim = new Rect(0, 0, w, h);
            GUI.color = new Color(0, 0, 0, 0.45f);
            GUI.DrawTexture(dim, _white);
            GUI.color = Color.white;
            Block(dim);

            var r = CenterRect(w, h, 440, 420);
            GUI.Box(r, GUIContent.none, _box);
            GUILayout.BeginArea(new Rect(r.x + 16, r.y + 12, r.width - 32, r.height - 24));
            GUILayout.Label(Loc.F("Nivå {0}!", level), _title);
            var row = _s.Progression.RewardsFor(level);
            if (row != null) GUILayout.Label(Loc.F("Belöning: {0} mynt, {1} diamanter", row.coinReward, row.gemReward), _label);
            GUILayout.Space(6);
            GUILayout.Label(Loc.T("Nytt:"), _label);
            foreach (var n in _s.Progression.UnlockNamesAt(level).Take(10)) GUILayout.Label("• " + n, _small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(Loc.T("Toppen!"), _bigButton, GUILayout.Height(52))) _levelUps.Dequeue();
            GUILayout.EndArea();
        }

        void DrawToasts(float w)
        {
            _toasts.RemoveAll(t => t.until < Time.unscaledTime);
            float y = 70;
            foreach (var t in _toasts)
            {
                var size = _bubble.CalcSize(new GUIContent(t.text)) + new Vector2(28, 14);
                GUI.Label(new Rect(w * 0.5f - size.x * 0.5f, y, size.x, size.y), t.text, _bubble);
                y += size.y + 4;
            }
        }

        // ---------- Hjälpare ----------

        void Header(string title)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(title, _title);
            if (GUILayout.Button("X", _button, GUILayout.Width(36))) _window = Window.None;
            GUILayout.EndHorizontal();
        }

        static Rect CenterRect(float w, float h, float rw, float rh)
        {
            rw = Mathf.Min(rw, w - 24);
            rh = Mathf.Min(rh, h - 90);
            return new Rect((w - rw) * 0.5f, Mathf.Max(70, (h - rh) * 0.5f), rw, rh);
        }

        void DrawBar(Rect r, float progress, Color color)
        {
            GUI.color = new Color(0, 0, 0, 0.35f);
            GUI.DrawTexture(r, _white);
            GUI.color = color;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(progress), r.height), _white);
            GUI.color = Color.white;
        }

        void DrawBarLayout(float progress)
        {
            var r = GUILayoutUtility.GetRect(100, 14, GUILayout.ExpandWidth(true));
            DrawBar(r, progress, new Color(0.5f, 0.9f, 0.5f));
        }

        void EnsureStyles()
        {
            if (_box != null) return;
            _white = Texture2D.whiteTexture;

            var bg = new Texture2D(1, 1);
            bg.SetPixel(0, 0, new Color(0.13f, 0.16f, 0.2f, 0.88f));
            bg.Apply();
            _box = new GUIStyle(GUI.skin.box) { padding = new RectOffset(8, 8, 8, 8) };
            _box.normal.background = bg;

            _label = new GUIStyle(GUI.skin.label) { fontSize = 17, richText = true, wordWrap = true };
            _label.normal.textColor = Color.white;
            _small = new GUIStyle(_label) { fontSize = 14 };
            _small.normal.textColor = new Color(0.85f, 0.9f, 0.95f);
            _title = new GUIStyle(_label) { fontSize = 24, fontStyle = FontStyle.Bold, wordWrap = false };
            _portrait = new GUIStyle(_title) { fontSize = 64, alignment = TextAnchor.MiddleCenter };
            _button = new GUIStyle(GUI.skin.button) { fontSize = 15, richText = true, wordWrap = true };
            _bigButton = new GUIStyle(_button) { fontSize = 22, fontStyle = FontStyle.Bold };

            var bubbleBg = new Texture2D(1, 1);
            bubbleBg.SetPixel(0, 0, new Color(1f, 0.98f, 0.92f, 0.95f));
            bubbleBg.Apply();
            _bubble = new GUIStyle(GUI.skin.button) { fontSize = 14, alignment = TextAnchor.MiddleCenter, wordWrap = false };
            _bubble.normal.background = bubbleBg;
            _bubble.hover.background = bubbleBg;
            _bubble.active.background = bubbleBg;
            _bubble.normal.textColor = new Color(0.2f, 0.2f, 0.25f);
            _bubble.hover.textColor = new Color(0.1f, 0.4f, 0.2f);
            _bubble.active.textColor = new Color(0.1f, 0.4f, 0.2f);
        }
    }

    /// <summary>Formatering av tider och namn för UI:t.</summary>
    public static class Fmt
    {
        public static string Duration(double seconds)
        {
            int s = Mathf.Max(0, Mathf.CeilToInt((float)seconds));
            if (s >= 3600) return Loc.F("{0} h {1:00} min", s / 3600, s % 3600 / 60);
            return $"{s / 60}:{s % 60:00}";
        }

        public static string PhaseName(string variant) => variant switch
        {
            "Phase1_Repaired" => Loc.T("Laga"),
            "Phase2_Painted" => Loc.T("Måla"),
            "Phase3_Decorated" => Loc.T("Dekorera"),
            _ => variant
        };
    }
}
