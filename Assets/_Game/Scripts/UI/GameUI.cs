using System;
using System.Collections.Generic;
using System.Linq;
using NG.Core;
using NG.Data;
using NG.Game;
using NG.State;
using NG.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace NG.UI
{
    /// <summary>
    /// Spelets UI i UI Toolkit. Ersätter platshållar-HUD:en (GameHud).
    ///
    /// Uppbyggnad:
    ///  - Utseendet står i Assets/_Game/UI/NG.uss. Koden sätter bara klassnamn ("panel", "btn-primary" ...).
    ///  - Delar byggs om när spelets tillstånd ändras (händelser från EventBus), inte varje bildruta.
    ///  - Det som ändras hela tiden (timers, mätare, om en knapp är klickbar) uppdateras varje bildruta
    ///    via små "bindningar" (Binder), så att knappar inte byts ut medan man trycker på dem.
    ///  - Ingen spellogik här: allt går via GameSession.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class GameUI : MonoBehaviour
    {
        enum Window { None, Shop, Storage, Orders, Debug, Settings }

        static (string label, PlaceableCategory[] cats)[] ShopTabs => new (string label, PlaceableCategory[] cats)[]
        {
            (Loc.T("Kvarter"), new[] { PlaceableCategory.Production, PlaceableCategory.Community, PlaceableCategory.House }),
            (Loc.T("Blommor"), new[] { PlaceableCategory.Plant }),
            (Loc.T("Träd & buskar"), new[] { PlaceableCategory.Tree, PlaceableCategory.Hedge }),
            (Loc.T("Dekor"), new[] { PlaceableCategory.Decor, PlaceableCategory.Water }),
            (Loc.T("Staket"), new[] { PlaceableCategory.Fence }),
            (Loc.T("Mark & sten"), new[] { PlaceableCategory.Path })
        };

        static readonly Color[] PaintColors =
        {
            new Color(0.56f, 0.83f, 1f), new Color(1f, 0.71f, 0.64f), new Color(1f, 0.89f, 0.48f),
            new Color(0.64f, 0.88f, 0.6f), new Color(0.78f, 0.62f, 1f), new Color(1f, 1f, 1f)
        };

        [SerializeField] StyleSheet styleSheet;

        GameSession _s;
        VisualElement _docRoot;
        Rect _appliedSafeArea;
        Vector2Int _appliedScreen;
        string _welcomeText;
        bool _confirmDelete;
        WorldInteraction _ia;
        WorldView _world;
        GameBootstrap _boot;
        Camera _cam;
        VisualElement _root;

        // Lager och delar
        VisualElement _questPanel, _selectionPanel, _placingBar, _windowLayer, _modalLayer, _toastLayer, _bubbleLayer, _bottomBar, _floatLayer, _workBar;
        int _shownWorkVersion = -1;
        Button _paintButton;
        Label _paintBanner;
        bool _paintMode;
        bool _storageSellTab;
        readonly List<(Label label, Vector3 world, float start)> _floats = new List<(Label, Vector3, float)>();
        Button _buildButton, _ordersButton, _storageButton;
        Label _pointer;

        // Guiden: raden "Nästa: ..." och skyltarna över låsta områden
        QuestGuide _guide;
        GuideStep _step;
        float _nextGuideUpdate;
        VisualElement _guidePanel;
        Label _guideText;
        Button _guideButton;
        string _shopHighlightId;
        readonly List<(MapExpansion area, Button sign)> _signs = new List<(MapExpansion, Button)>();

        // Bindningar per del
        readonly Binder _topBinder = new Binder();
        readonly Binder _questBinder = new Binder();
        readonly Binder _selectionBinder = new Binder();
        readonly Binder _placingBinder = new Binder();
        readonly Binder _workBinder = new Binder();
        readonly Binder _windowBinder = new Binder();
        readonly Binder _modalBinder = new Binder();

        // Tillstånd i UI:t
        Window _window;
        int _shopTab;
        bool _showDaily;
        readonly Queue<int> _levelUps = new Queue<int>();
        bool _dirtyQuests, _dirtySelection, _dirtyWindow, _dirtyModal = true;
        string _shownSelectionId;
        MapExpansion _shownExpansion;
        WorldInteraction.Mode _shownMode;
        string _shownModalKey;
        readonly List<(Label label, float until)> _toasts = new List<(Label, float)>();
        readonly List<BubbleSlot> _bubbles = new List<BubbleSlot>();
        readonly List<Action> _unsubscribe = new List<Action>();

        class BubbleSlot
        {
            public Button button;
            public Action action;
        }

        /// <summary>Uppdaterare som körs varje bildruta för en del av UI:t.</summary>
        sealed class Binder
        {
            readonly List<Action> _actions = new List<Action>();
            public void Clear() => _actions.Clear();
            public void Add(Action a) => _actions.Add(a);
            public void Run()
            {
                foreach (var a in _actions) a();
            }
        }

        // ---------- Start ----------

        public void Bind(GameSession session, WorldInteraction interaction, WorldView world)
        {
            _s = session;
            _ia = interaction;
            _world = world;
            _boot = GetComponent<GameBootstrap>();
            _cam = Camera.main;

            var doc = GetComponent<UIDocument>();
            _docRoot = doc.rootVisualElement;
            _docRoot.Clear();
            if (styleSheet != null) _docRoot.styleSheets.Add(styleSheet);
            _docRoot.pickingMode = PickingMode.Ignore;
            // Allt UI ligger i "safe area": undviker notch, kamerahål och rundade hörn på telefoner.
            _root = new VisualElement { name = "safe-area", pickingMode = PickingMode.Ignore };
            _root.AddToClassList("root");
            _root.style.position = Position.Absolute;
            _docRoot.Add(_root);
            _welcomeText = BuildWelcomeSummary();

            _bubbleLayer = Layer("bubbles");
            BuildTopBar();
            _questPanel = Panel("quest-panel");
            _selectionPanel = Panel("selection-panel");
            _bottomBar = new VisualElement { pickingMode = PickingMode.Ignore };
            _bottomBar.AddToClassList("bottom-bar");
            _root.Add(_bottomBar);
            _buildButton = Btn(Loc.T("Bygg"), () => { _paintMode = false; Toggle(Window.Shop); }, "btn", "btn-gold", "btn-big");
            _bottomBar.Add(_buildButton);
            _paintButton = Btn(Loc.T("Måla"), () => { _paintMode = !_paintMode; _ia.ClearSelection(); }, "btn", "btn-big", "btn-paint");
            _bottomBar.Add(_paintButton);
            var photoButton = Btn(Loc.T("Foto"), TakePhoto, "btn", "btn-big");
            _bottomBar.Add(photoButton);
            _topBinder.Add(() =>
            {
                // Knappar visas först när de behövs, så att starten inte blir rörig.
                bool anyHouseDone = _s.World.Objects.Any(o => o.renovation != null && o.renovation.complete);
                Show(_buildButton, _s.Quests.HasReached(ObjectiveType.Own) || _s.Progression.Level >= 2);
                Show(_paintButton, anyHouseDone);
                Show(photoButton, anyHouseDone);
                _paintButton.EnableInClassList("tab-active", _paintMode);
                _paintButton.text = _paintMode ? Loc.T("Klar") : Loc.T("Måla");
            });
            _paintBanner = Text(Loc.T("Färgläge: tryck på ett färdigrenoverat hus för att byta fasad."), "toast");
            _paintBanner.AddToClassList("paint-banner");
            _paintBanner.pickingMode = PickingMode.Ignore;
            _root.Add(_paintBanner);
            _placingBar = Panel("placing-bar");
            _workBar = Panel("work-bar");
            BuildGuide();
            BuildSigns();
            _windowLayer = Layer("windows");
            _toastLayer = Layer("toasts");
            _toastLayer.AddToClassList("toasts");
            _pointer = new Label(Loc.T("Här!")) { pickingMode = PickingMode.Ignore };
            _pointer.AddToClassList("pointer");
            _root.Add(_pointer);
            _modalLayer = Layer("modals");

            InputGate.UiHitTest = IsOverUi;

            Sub<QuestsChanged>(_ => { _dirtyQuests = true; _nextGuideUpdate = 0f; });
            Sub<ObjectChanged>(e => { if (e.InstanceId == _ia.SelectedId) _dirtySelection = true; });
            Sub<ObjectRemoved>(_ => _dirtySelection = true);
            Sub<InventoryChanged>(_ => { _dirtyWindow = true; _dirtySelection = true; });
            Sub<OrdersChanged>(_ => _dirtyWindow = true);
            Sub<ExpansionUnlocked>(_ => _dirtySelection = true);
            Sub<LevelUp>(e => { _levelUps.Enqueue(e.NewLevel); _dirtyModal = true; _dirtyWindow = true; });
            Sub<GameMessage>(e => Toast(e.Text));
            Sub<FloatingText>(e => Float(e.Position, e.Text));
            _floatLayer = Layer("floats");

            _dirtyQuests = _dirtySelection = _dirtyWindow = _dirtyModal = true;
        }

        void Sub<T>(Action<T> handler) where T : struct
        {
            EventBus.Subscribe(handler);
            _unsubscribe.Add(() => EventBus.Unsubscribe(handler));
        }

        void OnDestroy()
        {
            foreach (var u in _unsubscribe) u();
            if (InputGate.UiHitTest == (Func<Vector2, bool>)IsOverUi) InputGate.UiHitTest = null;
        }

        // ---------- Bildruta ----------

        void Update()
        {
            if (_s == null) return;
            if (_cam == null) _cam = Camera.main;
            ApplySafeArea();
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) HandleBack();

            bool placing = _ia.CurrentMode == WorldInteraction.Mode.Placing;
            if (_ia.SelectedId != _shownSelectionId || _ia.SelectedExpansion != _shownExpansion || _ia.CurrentMode != _shownMode)
                _dirtySelection = true;

            if (_dirtyQuests) { _dirtyQuests = false; RebuildQuests(); }
            if (_dirtySelection) { _dirtySelection = false; RebuildSelection(); }
            if (_dirtyWindow) { _dirtyWindow = false; RebuildWindow(); }

            string modalKey = CurrentModalKey();
            if (_dirtyModal || modalKey != _shownModalKey) { _dirtyModal = false; RebuildModal(modalKey); }

            bool working = _ia.CurrentMode == WorldInteraction.Mode.Working;
            if (working && _ia.Work.Version != _shownWorkVersion) RebuildWorkBar();
            Show(_workBar, working);
            _questPanel.style.display = !placing && !working && _window == Window.None && _s.Quests.Active.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _bottomBar.style.display = placing || working ? DisplayStyle.None : DisplayStyle.Flex;
            _paintBanner.style.display = _paintMode && !placing && !working ? DisplayStyle.Flex : DisplayStyle.None;
            _placingBar.style.display = placing ? DisplayStyle.Flex : DisplayStyle.None;
            InputGate.ModalOpen = modalKey != null;

            _topBinder.Run();
            _questBinder.Run();
            _selectionBinder.Run();
            _placingBinder.Run();
            if (working) _workBinder.Run();
            _windowBinder.Run();
            _modalBinder.Run();

            UpdateGuide();
            UpdateBubbles();
            UpdateSigns();
            UpdatePointer();
            UpdateToasts();
            UpdateFloats();
        }

        bool IsOverUi(Vector2 screenPos)
        {
            if (_docRoot?.panel == null) return false;
            var panelPos = RuntimePanelUtils.ScreenToPanel(_docRoot.panel, new Vector2(screenPos.x, Screen.height - screenPos.y));
            var picked = _docRoot.panel.Pick(panelPos);
            return picked != null && picked != _root && picked != _docRoot;
        }

        void ApplySafeArea()
        {
            var panel = _docRoot?.panel;
            if (panel == null) return;
            var sa = Screen.safeArea;
            var screen = new Vector2Int(Screen.width, Screen.height);
            if (sa == _appliedSafeArea && screen == _appliedScreen) return;
            _appliedSafeArea = sa;
            _appliedScreen = screen;
            var topLeft = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(sa.xMin, Screen.height - sa.yMax));
            var bottomRight = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(sa.xMax, Screen.height - sa.yMin));
            var full = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(Screen.width, Screen.height));
            _root.style.left = topLeft.x;
            _root.style.top = topLeft.y;
            _root.style.right = Mathf.Max(0f, full.x - bottomRight.x);
            _root.style.bottom = Mathf.Max(0f, full.y - bottomRight.y);
        }

        /// <summary>Androids bakåtknapp (och Esc på dator): stäng det som är öppet, ett steg i taget.</summary>
        void HandleBack()
        {
            if (_shownModalKey == "daily") { _showDaily = false; _dirtyModal = true; return; }
            if (_shownModalKey == "welcome") { _welcomeText = null; _dirtyModal = true; return; }
            if (_shownModalKey != null) return; // villkor, karaktärsval och nivå upp måste besvaras
            if (_window != Window.None) { _window = Window.None; _dirtyWindow = true; return; }
            if (_ia.CurrentMode == WorldInteraction.Mode.Placing) { _ia.CancelPlacing(); return; }
            if (_ia.CurrentMode == WorldInteraction.Mode.Working) { _ia.StopWork(); return; }
            if (_paintMode) { _paintMode = false; return; }
            _ia.ClearSelection();
        }

        /// <summary>Vad som hänt medan spelaren var borta (minst 5 minuter). Null = visa ingen ruta.</summary>
        string BuildWelcomeSummary()
        {
            if (_s.NeedsTerms || _s.NeedsCharacter || _s.State.savedAtUnix <= 0) return null;
            long away = TimeService.UnixNow - _s.State.savedAtUnix;
            if (away < 300) return null;
            int harvest = 0, ready = 0, income = 0;
            foreach (var o in _s.World.Objects)
            {
                if (_s.Growth.CanHarvest(o)) harvest++;
                ready += _s.Production.ReadyCount(o);
                if (_s.Community.CanCollect(o)) income++;
            }
            var lines = new List<string>();
            if (harvest > 0) lines.Add(Loc.F("• {0} växter är redo att skördas", harvest));
            if (ready > 0) lines.Add(Loc.F("• {0} varor är klara i affärerna", ready));
            if (income > 0) lines.Add(Loc.F("• {0} kvartersbyggnader har intäkter att hämta", income));
            if (_s.Orders.IsUnlocked && _s.Orders.Orders.Count > 0) lines.Add(Loc.F("• {0} grannar väntar på Grannskapstavlan", _s.Orders.Orders.Count));
            if (_s.Daily.CanClaim) lines.Add(Loc.T("• Dagens gåva väntar"));
            if (lines.Count == 0) return null;
            return Loc.F("Du var borta i {0}. Under tiden:\n", Fmt.Duration(away)) + string.Join("\n", lines);
        }

        // ---------- Toppfält ----------

        void BuildTopBar()
        {
            var bar = new VisualElement { pickingMode = PickingMode.Ignore };
            bar.AddToClassList("topbar");
            _root.Add(bar);

            var profileChip = Chip(bar);
            var avatar = new Label();
            avatar.AddToClassList("avatar");
            profileChip.Add(avatar);
            var playerName = Text("", "chip-label");
            profileChip.Add(playerName);
            _topBinder.Add(() =>
            {
                avatar.text = _s.PlayerName.Substring(0, 1);
                avatar.EnableInClassList("avatar-sofia", _s.State.character == "sofia");
                playerName.text = _s.PlayerName;
            });

            var levelChip = Chip(bar);
            var badge = new Label();
            badge.AddToClassList("level-badge");
            levelChip.Add(badge);
            var xpCol = new VisualElement();
            var xpText = Text("", "small");
            xpCol.Add(xpText);
            var xpBar = ProgressBar(() => _s.Progression.LevelProgress, _topBinder, "bar-xp");
            xpCol.Add(xpBar);
            levelChip.Add(xpCol);
            _topBinder.Add(() =>
            {
                badge.text = _s.Progression.Level.ToString();
                xpText.text = Loc.F("{0} / {1} XP", _s.Progression.Xp, _s.Progression.XpToNext);
            });

            var coinChip = Chip(bar);
            coinChip.Add(Dot("coin-dot"));
            var coins = Text("", "chip-label");
            coinChip.Add(coins);
            var gemChip = Chip(bar);
            gemChip.Add(Dot("gem-dot"));
            var gems = Text("", "chip-label");
            gemChip.Add(gems);
            var charmChip = Chip(bar);
            charmChip.Add(Dot("charm-dot"));
            var charm = Text("", "chip-label");
            charmChip.Add(charm);
            _topBinder.Add(() =>
            {
                coins.text = _s.Wallet.Get(CurrencyType.Coins).ToString("N0");
                gems.text = _s.Wallet.Get(CurrencyType.Gems).ToString("N0");
                charm.text = Loc.F("Charm {0}", _s.World.Charm);
            });

            bar.Add(new VisualElement { pickingMode = PickingMode.Ignore, name = "spacer" });
            bar.Q("spacer").AddToClassList("spacer");

            var daily = Btn(Loc.T("Dagens gåva"), () => { _showDaily = true; _dirtyModal = true; }, "btn", "btn-gold");
            bar.Add(daily);
            _topBinder.Add(() => Show(daily, _s.Daily.CanClaim && _s.Progression.Level >= 1));

            _storageButton = Btn(Loc.T("Lager"), () => Toggle(Window.Storage), "btn");
            bar.Add(_storageButton);
            _topBinder.Add(() => Show(_storageButton, _s.Inventory.Total > 0 || _s.Quests.HasReached(ObjectiveType.Harvest)));
            _ordersButton = Btn(Loc.T("Grannskapstavlan"), () => Toggle(Window.Orders), "btn");
            bar.Add(_ordersButton);
            _topBinder.Add(() =>
            {
                _ordersButton.text = Loc.F("Grannskapstavlan ({0})", _s.Orders.Orders.Count);
                Show(_ordersButton, _s.Orders.IsUnlocked && (_s.Quests.HasReached(ObjectiveType.Deliver) || _s.Progression.Level >= 2));
            });
            bar.Add(Btn(Loc.T("Meny"), () => Toggle(Window.Settings), "btn"));
        }

        static void Show(VisualElement e, bool visible) => e.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

        void Toggle(Window w)
        {
            _shopHighlightId = null;
            _window = _window == w ? Window.None : w;
            _dirtyWindow = true;
        }

        // ---------- Uppdrag ----------

        void RebuildQuests()
        {
            _questBinder.Clear();
            _questPanel.Clear();
            var scroll = new ScrollView();
            _questPanel.Add(scroll);
            foreach (var q in _s.Quests.Active)
            {
                var def = _s.Quests.Def(q);
                if (def == null) continue;
                var card = Card();
                if (def.neighbor != null)
                {
                    var nb = Text(def.neighbor.DisplayName, "neighbor-name");
                    nb.style.color = Color.Lerp(def.neighbor.color, Color.black, 0.35f);
                    card.Add(nb);
                }
                card.Add(Text(def.DisplayName, "subtitle"));
                for (int i = 0; i < def.objectives.Length; i++)
                {
                    int index = i;
                    var line = Text("", "text");
                    card.Add(line);
                    _questBinder.Add(() => line.text = "• " + _s.Quests.Describe(q, index));
                }
                string reward = Loc.F("{0} mynt", def.rewardCoins) + (def.rewardGems > 0 ? Loc.F(", {0} diamanter", def.rewardGems) : "") + Loc.F(", {0} XP", def.rewardXp);
                var claim = Btn(Loc.F("Hämta belöning\n{0}", reward), () => Report(_s.Quests.Claim(q)), "btn", "btn-primary");
                card.Add(claim);
                _questBinder.Add(() => claim.style.display = _s.Quests.IsComplete(q) ? DisplayStyle.Flex : DisplayStyle.None);
                scroll.Add(card);
            }
        }

        // ---------- Markerat objekt ----------

        void RebuildSelection()
        {
            _shownSelectionId = _ia.SelectedId;
            _shownExpansion = _ia.SelectedExpansion;
            _shownMode = _ia.CurrentMode;
            _selectionBinder.Clear();
            _selectionPanel.Clear();
            RebuildPlacingBar();

            var o = _s.World.Get(_ia.SelectedId);
            bool idle = _ia.CurrentMode == WorldInteraction.Mode.Idle;
            if (idle && o != null) BuildObjectPanel(o);
            else if (idle && _ia.SelectedExpansion != null) BuildExpansionPanel(_ia.SelectedExpansion);
            _selectionPanel.style.display = _selectionPanel.childCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        void BuildObjectPanel(PlacedObjectState o)
        {
            var def = _s.World.Def(o);
            if (def == null) return;
            var p = _selectionPanel;
            p.Add(Header(def.DisplayName, () => _ia.ClearSelection()));
            var b = _selectionBinder;

            if (o.build != null)
            {
                var t = Text("", "text");
                p.Add(t);
                p.Add(ProgressBar(() => Timers.Progress(o.build), b));
                b.Add(() => t.text = Loc.F("Bygger ... {0} kvar", Fmt.Duration(Timers.Remaining(o.build))));
                p.Add(SpeedUp(() => o.build != null ? TimeService.SpeedUpGemCost(Timers.Remaining(o.build)) : 0,
                    () => _s.World.SpeedUpBuild(o), b));
            }
            else if (_s.Renovation.IsRenovatable(o)) BuildHousePanel(o);
            else if (def is PlantDefinition plant) BuildPlantPanel(o, plant);
            else if (def is ProductionDefinition prod) BuildProductionPanel(o, prod);
            else if (def is CommunityDefinition community) BuildCommunityPanel(o, community);
            else if (o.decayed) p.Add(Text(Loc.T("Grått och slitet. Renovera huset intill så får det tillbaka färgen."), "small"));
            else p.Add(Text(Loc.F("Skönhet +{0}", def.beautyScore), "small"));

            var row = Row();
            if (_s.World.CanMove(o, out var fixedReason)) row.Add(Btn(Loc.T("Flytta"), () => _ia.BeginMove(o.instanceId), "btn", "grow"));
            else p.Add(Text(fixedReason, "small"));
            if (_s.World.CanSell(o))
                row.Add(Btn(Loc.F("Sälj (+{0})", _s.World.SellValue(o)), () => Report(_s.World.Sell(o)), "btn", "grow"));
            p.Add(row);
        }

        void BuildHousePanel(PlacedObjectState o)
        {
            var p = _selectionPanel;
            var b = _selectionBinder;
            var reno = _s.Renovation;
            var nb = _s.Content.AllOf<NeighborDefinition>().FirstOrDefault(n => n.house != null && n.house.Id == o.definitionId);
            if (nb != null) p.Add(Text(Loc.F("Här bor {0}", nb.DisplayName), "small"));

            if (reno.IsComplete(o))
            {
                p.Add(Text(Loc.T("Färdigrenoverat!"), "subtitle"));
                p.Add(Text(Loc.T("Fasad"), "small"));
                var original = Btn(Loc.T("Original"), () => Report(reno.SetFacade(o, null)), "btn");
                if (string.IsNullOrEmpty(o.renovation.facadeId)) original.AddToClassList("tab-active");
                p.Add(original);
                foreach (var f in reno.Facades(o).OrderBy(f => f.unlockLevel))
                {
                    var facade = f;
                    bool unlocked = reno.IsFacadeUnlocked(facade);
                    string facadeCost = facade.coinCost > 0 ? Loc.F(" · {0} mynt", facade.coinCost) : "";
                    var row = Row();
                    var sw = new VisualElement();
                    sw.AddToClassList("swatch");
                    sw.style.backgroundColor = facade.color;
                    row.Add(sw);
                    var btn = Btn(unlocked ? facade.DisplayName + facadeCost : Loc.F("{0} – nivå {1}", facade.DisplayName, facade.unlockLevel),
                        () => Report(reno.SetFacade(o, facade)), "btn", "grow");
                    if (o.renovation.facadeId == facade.Id) btn.AddToClassList("tab-active");
                    btn.SetEnabled(unlocked);
                    row.Add(btn);
                    p.Add(row);
                }
                return;
            }

            p.Add(Text(Loc.F("Renovering: fas {0} av {1}", o.renovation.phase, reno.PhaseCount(o)), "subtitle"));
            if (reno.IsInProgress(o))
            {
                var t = Text("", "text");
                p.Add(ProgressBar(() => o.renovation.active != null ? Timers.Progress(o.renovation.active) : 1f, b));
                p.Add(t);
                b.Add(() => t.text = o.renovation.active != null ? Loc.F("{0} kvar", Fmt.Duration(Timers.Remaining(o.renovation.active))) : "");
                p.Add(SpeedUp(() => reno.SpeedUpCost(o), () => reno.SpeedUp(o), b));
                return;
            }

            var next = reno.NextPhase(o);
            if (next == null) return;
            if (reno.NeedsWork(o))
            {
                p.Add(Text(Loc.T("Betalt och klart att börja!"), "text"));
                p.Add(Btn(Loc.T("Fortsätt"), () => _ia.BeginWork(o.instanceId), "btn", "btn-primary", "btn-big"));
                return;
            }
            p.Add(Text(Loc.F("Nästa: {0}", Fmt.PhaseName(next.variantName)), "text"));
            string cost = next.cost.amount > 0 ? $"{next.cost.amount} {WalletService.Name(next.cost.currency)}" : Loc.T("Gratis");
            string mats = InventoryService.Format(next.materials);
            p.Add(Text(Loc.F("{0}{1} · {2} · +{3} XP", cost, (mats.Length > 0 ? ", " + mats : ""), Fmt.Duration(reno.WaitSeconds(next, true)), next.xpReward), "small"));
            var go = Btn(Loc.T("Renovera"), () =>
            {
                var started = reno.StartNext(o);
                Report(started);
                if (started.Ok) _ia.BeginWork(o.instanceId);
            }, "btn", "btn-primary", "btn-big");
            p.Add(go);
            var why = Text("", "warn");
            p.Add(why);
            b.Add(() =>
            {
                bool can = reno.CanStartNext(o, out var reason);
                go.SetEnabled(can);
                why.text = can ? "" : reason;
            });
        }

        void BuildPlantPanel(PlacedObjectState o, PlantDefinition plant)
        {
            var p = _selectionPanel;
            var b = _selectionBinder;
            var g = _s.Growth;
            if (o.decayed)
            {
                p.Add(Text(Loc.T("Vissen. Renovera huset intill så kommer den tillbaka."), "small"));
                return;
            }
            var status = Text("", "text");
            p.Add(status);
            var bar = ProgressBar(() => o.growth != null ? Timers.Progress(o.growth) : 1f, b);
            p.Add(bar);
            var speed = SpeedUp(() => g.SpeedUpCost(o), () => g.SpeedUp(o), b);
            p.Add(speed);
            Button harvest = null;
            if (plant.IsHarvestable)
            {
                p.Add(Text(Loc.F("Ger {0} {1}", plant.harvest.amount, plant.harvest.resource.DisplayName), "small"));
                harvest = Btn(Loc.T("Skörda"), () => Report(g.Harvest(o)), "btn", "btn-primary", "btn-big");
                p.Add(harvest);
            }
            b.Add(() =>
            {
                bool growing = g.IsGrowing(o);
                status.text = growing ? Loc.F("Växer ... {0} kvar", Fmt.Duration(Timers.Remaining(o.growth))) : plant.IsHarvestable ? Loc.T("Redo att skördas!") : Loc.T("I full blom.");
                bar.style.display = growing ? DisplayStyle.Flex : DisplayStyle.None;
                speed.style.display = growing ? DisplayStyle.Flex : DisplayStyle.None;
                if (harvest != null) harvest.SetEnabled(g.CanHarvest(o));
            });
        }

        void BuildProductionPanel(PlacedObjectState o, ProductionDefinition def)
        {
            var p = _selectionPanel;
            var b = _selectionBinder;
            var prod = _s.Production;

            var collect = Btn("", () => Report(prod.Collect(o)), "btn", "btn-primary", "btn-big");
            p.Add(collect);
            b.Add(() =>
            {
                int n = prod.ReadyCount(o);
                collect.text = Loc.F("Hämta {0} färdiga", n);
                collect.style.display = n > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            });

            var queue = Text("", "small");
            p.Add(queue);
            p.Add(ProgressBar(() => prod.CurrentProgress(o), b));
            b.Add(() =>
            {
                var names = o.production.queue.Select(id => prod.Recipe(id)?.DisplayName ?? id).ToList();
                queue.text = names.Count == 0
                    ? Loc.F("Kö 0/{0}: inget pågår", def.queueSize)
                    : Loc.F("Kö {0}/{1}: {2} ({3})", names.Count, def.queueSize, names[0], Fmt.Duration(prod.CurrentRemaining(o))) +
                      (names.Count > 1 ? Loc.T(", sedan ") + string.Join(", ", names.Skip(1)) : "");
            });
            var speed = SpeedUp(() => prod.SpeedUpCost(o), () => prod.SpeedUp(o), b);
            p.Add(speed);
            b.Add(() => speed.style.display = prod.IsWorking(o) ? DisplayStyle.Flex : DisplayStyle.None);

            p.Add(Text(Loc.T("Recept"), "subtitle"));
            var scroll = new ScrollView();
            scroll.style.maxHeight = 260;
            p.Add(scroll);
            foreach (var r in prod.Recipes(o))
            {
                var recipe = r;
                bool unlocked = _s.Progression.IsUnlocked(recipe);
                string text = unlocked
                    ? Loc.F("{0}\n{1} · {2}", recipe.DisplayName, InventoryService.Format(recipe.inputs), Fmt.Duration(recipe.durationSec))
                    : Loc.F("{0} – nivå {1}", recipe.DisplayName, recipe.unlockLevel);
                var btn = Btn(text, () => Report(prod.Enqueue(o, recipe)), "btn");
                scroll.Add(btn);
                b.Add(() => btn.SetEnabled(prod.CanEnqueue(o, recipe, out _)));
            }
        }

        void BuildCommunityPanel(PlacedObjectState o, CommunityDefinition def)
        {
            var p = _selectionPanel;
            var b = _selectionBinder;
            var c = _s.Community;
            p.Add(Text(Loc.F("Ger {0} mynt och {1} XP var {2}", def.incomeCoins, def.incomeXp, Fmt.Duration(def.incomeIntervalSec)), "small"));
            var status = Text("", "text");
            p.Add(status);
            p.Add(ProgressBar(() => o.income != null ? Timers.Progress(o.income) : 0f, b));
            var collect = Btn(Loc.T("Hämta"), () => Report(c.Collect(o)), "btn", "btn-primary", "btn-big");
            p.Add(collect);
            b.Add(() =>
            {
                bool ready = c.CanCollect(o);
                status.text = ready ? Loc.T("Redo att hämta!") : Loc.F("Nästa om {0}", Fmt.Duration(c.Remaining(o)));
                collect.SetEnabled(ready);
            });
        }

        void BuildExpansionPanel(MapExpansion e)
        {
            var p = _selectionPanel;
            p.Add(Header(string.IsNullOrEmpty(e.name) ? Loc.T("Nytt område") : e.DisplayName, () => _ia.ClearSelection()));
            p.Add(Text(Loc.F("Kräver nivå {0} · {1:N0} mynt", e.requiredLevel, e.coinCost), "text"));
            var btn = Btn(Loc.T("Lås upp"), () =>
            {
                var r = _s.World.UnlockExpansion(e);
                Report(r);
                if (r.Ok) _ia.ClearSelection();
            }, "btn", "btn-primary", "btn-big");
            p.Add(btn);
            _selectionBinder.Add(() => btn.SetEnabled(_s.Progression.Level >= e.requiredLevel && _s.Wallet.CanAfford(CurrencyType.Coins, e.coinCost)));
        }

        // ---------- Byggläge ----------

        /// <summary>Rutan längst ner medan man skrubbar, spikar, målar eller pyntar.</summary>
        void RebuildWorkBar()
        {
            var work = _ia.Work;
            _shownWorkVersion = work.Version;
            _workBinder.Clear();
            _workBar.Clear();
            if (!work.Active) return;
            var house = work.House;
            var reno = _s.Renovation;
            string hint = work.Current switch
            {
                RenovationWork.Job.Scrub => Loc.T("Skrubba: gnugga bort smutsen med fingret"),
                RenovationWork.Job.Hammer => Loc.T("Spika: tryck tre gånger på varje bräda"),
                RenovationWork.Job.Paint => Loc.T("Måla: välj färg och dra fingret över väggarna"),
                _ => Loc.T("Pynta: tryck på ringarna och sätt ut blommor")
            };
            _workBar.Add(Text(hint, "guide-text"));

            if (work.Current == RenovationWork.Job.Paint)
            {
                var colors = Row();
                AddSwatch(colors, null, reno.Def(house).color);
                foreach (var f in reno.Facades(house).Where(f => reno.IsFacadeUnlocked(f) && f.coinCost <= 0).OrderBy(f => f.unlockLevel))
                    AddSwatch(colors, f, f.color);
                _workBar.Add(colors);
            }

            _workBar.Add(ProgressBar(() => work.Progress, _workBinder));
            var row = Row();
            row.Add(Btn(Loc.T("Pausa"), () => _ia.StopWork(), "btn", "grow"));
            var phase = reno.NextPhase(house);
            if (phase != null)
                row.Add(Btn(Loc.F("Låt hantverkarna göra det ({0})", Fmt.Duration(reno.WaitSeconds(phase, false))),
                    () => Report(reno.FinishWork(house, false)), "btn", "grow"));
            _workBar.Add(row);

            void AddSwatch(VisualElement parent, FacadeDefinition facade, Color color)
            {
                var swatch = Btn("", () => work.ChooseFacade(facade), "swatch");
                swatch.style.backgroundColor = color;
                if (work.Facade == facade) swatch.AddToClassList("swatch-active");
                parent.Add(swatch);
            }
        }

        void RebuildPlacingBar()
        {
            _placingBinder.Clear();
            _placingBar.Clear();
            var def = _ia.PlacingDef;
            if (_ia.CurrentMode != WorldInteraction.Mode.Placing || def == null) return;
            bool moving = _ia.MovingId != null;
            _placingBar.Add(Text(moving ? Loc.F("Flytta {0}", def.DisplayName) : $"{def.DisplayName} – {WalletService.Format(def.cost)}", "subtitle"));
            var hint = Text("", "small");
            _placingBar.Add(hint);
            var row = Row();
            var confirm = Btn(Loc.T("Bekräfta"), () => _ia.Confirm(), "btn", "btn-primary", "grow");
            row.Add(confirm);
            row.Add(Btn(Loc.T("Rotera"), () => _ia.Rotate(), "btn", "grow"));
            row.Add(Btn(Loc.T("Klar"), () => _ia.CancelPlacing(), "btn", "grow"));
            _placingBar.Add(row);
            _placingBinder.Add(() =>
            {
                confirm.SetEnabled(_ia.PlacementValid);
                hint.text = _ia.PlacementValid ? Loc.T("Dra objektet eller tryck där det ska stå.") : _ia.PlacementReason;
            });
        }

        // ---------- Fönster ----------

        void RebuildWindow()
        {
            _windowBinder.Clear();
            _windowLayer.Clear();
            if (_window == Window.None) return;
            var w = Panel("window", _windowLayer);
            switch (_window)
            {
                case Window.Shop: BuildShop(w); break;
                case Window.Storage: BuildStorage(w); break;
                case Window.Orders: BuildOrders(w); break;
                case Window.Debug: BuildDebug(w); break;
                case Window.Settings: BuildSettings(w); break;
            }
        }

        VisualElement WindowHeader(VisualElement w, string title)
        {
            var h = Header(title, () => { _window = Window.None; _dirtyWindow = true; });
            w.Add(h);
            return h;
        }

        void BuildShop(VisualElement w)
        {
            WindowHeader(w, Loc.T("Bygg"));
            var tabs = Row();
            for (int i = 0; i < ShopTabs.Length; i++)
            {
                int index = i;
                var tab = Btn(ShopTabs[i].label, () => { _shopTab = index; _dirtyWindow = true; }, "btn", "tab", "grow");
                if (i == _shopTab) tab.AddToClassList("tab-active");
                tabs.Add(tab);
            }
            w.Add(tabs);

            var scroll = new ScrollView();
            scroll.AddToClassList("grow");
            var grid = new VisualElement();
            grid.AddToClassList("wrap");
            scroll.Add(grid);
            w.Add(scroll);

            var cats = ShopTabs[_shopTab].cats;
            foreach (var d in _s.Content.AllOf<PlaceableDefinition>()
                         .Where(d => d.inShop && cats.Contains(d.category))
                         .OrderBy(d => d.unlockLevel).ThenBy(d => d.DisplayName))
            {
                var def = d;
                bool unlocked = _s.Progression.IsUnlocked(def);
                string text = unlocked
                    ? $"<b>{def.DisplayName}</b>\n{WalletService.Format(def.cost)}" + (def.buildTimeSec > 0 ? $"\n{Fmt.Duration(def.buildTimeSec)}" : "")
                    : Loc.F("<b>{0}</b>\nNivå {1}", def.DisplayName, def.unlockLevel);
                var item = Btn(text, () =>
                {
                    _window = Window.None;
                    _dirtyWindow = true;
                    _ia.BeginPlace(def);
                }, "btn", "shop-item");
                if (def.Id == _shopHighlightId) item.AddToClassList("shop-target");
                grid.Add(item);
                _windowBinder.Add(() => item.SetEnabled(_s.World.CanBuy(def, out _)));
            }
        }

        void BuildStorage(VisualElement w)
        {
            WindowHeader(w, Loc.T("Förrådet"));
            var tabs = Row();
            var t1 = Btn(Loc.T("Lager"), () => { _storageSellTab = false; _dirtyWindow = true; }, "btn", "tab", "grow");
            var t2 = Btn(Loc.T("Sälj"), () => { _storageSellTab = true; _dirtyWindow = true; }, "btn", "tab", "grow");
            (_storageSellTab ? t2 : t1).AddToClassList("tab-active");
            tabs.Add(t1);
            tabs.Add(t2);
            w.Add(tabs);

            var capacity = Row();
            var capText = Text("", "text");
            capText.AddToClassList("grow");
            capacity.Add(capText);
            var upgrade = Btn("", () => Report(_s.Inventory.UpgradeStorage()), "btn", "btn-gold");
            capacity.Add(upgrade);
            w.Add(capacity);
            w.Add(ProgressBar(() => (float)_s.Inventory.Total / Mathf.Max(1, _s.Inventory.Capacity), _windowBinder));
            _windowBinder.Add(() =>
            {
                capText.text = Loc.F("{0} / {1} platser", _s.Inventory.Total, _s.Inventory.Capacity);
                upgrade.text = Loc.F("Bygg ut (+{0}) · {1} mynt", _s.Config.storagePerUpgrade, _s.Inventory.UpgradeCost);
                upgrade.SetEnabled(_s.Wallet.CanAfford(CurrencyType.Coins, _s.Inventory.UpgradeCost));
            });

            var items = _s.Inventory.All.Where(kv => kv.Value > 0).OrderBy(kv => _s.Inventory.NameOf(kv.Key)).ToList();
            if (items.Count == 0) w.Add(Text(Loc.T("Tomt. Odla och skörda för att fylla förrådet."), "small"));
            if (_storageSellTab)
            {
                BuildSellList(w, items);
                return;
            }
            var scroll = new ScrollView();
            scroll.AddToClassList("grow");
            var grid = new VisualElement();
            grid.AddToClassList("wrap");
            scroll.Add(grid);
            w.Add(scroll);
            foreach (var kv in items)
            {
                var card = Card();
                card.style.width = 150;
                card.style.marginRight = 8;
                if (_s.Content.TryGet<ResourceDefinition>(kv.Key, out var res))
                {
                    var dot = Dot("coin-dot");
                    dot.style.backgroundColor = res.color;
                    card.Add(dot);
                }
                card.Add(Text(_s.Inventory.NameOf(kv.Key), "subtitle"));
                card.Add(Text(Loc.F("{0} st", kv.Value), "text"));
                grid.Add(card);
            }
        }

        /// <summary>Sälj-fliken: sälj varor ur förrådet för mynt.</summary>
        void BuildSellList(VisualElement w, List<KeyValuePair<string, int>> items)
        {
            var scroll = new ScrollView();
            scroll.AddToClassList("grow");
            w.Add(scroll);
            foreach (var kv in items)
            {
                string id = kv.Key;
                int price = _s.Inventory.PriceOf(id);
                var row = Row();
                row.AddToClassList("card");
                var name = Text($"{_s.Inventory.NameOf(id)}  ×{kv.Value}", "subtitle");
                name.AddToClassList("grow");
                row.Add(name);
                row.Add(Text(Loc.F("{0} mynt/st", price), "small"));
                row.Add(Btn(Loc.T("Sälj 1"), () => Report(_s.Inventory.Sell(id, 1)), "btn"));
                row.Add(Btn(Loc.F("Sälj alla ({0})", price * kv.Value), () => Report(_s.Inventory.Sell(id, int.MaxValue)), "btn", "btn-gold"));
                scroll.Add(row);
            }
        }

        void BuildOrders(VisualElement w)
        {
            WindowHeader(w, Loc.T("Grannskapstavlan"));
            var b = _windowBinder;
            if (_s.Orders.Orders.Count == 0)
            {
                var wait = Text("", "small");
                w.Add(wait);
                b.Add(() => wait.text = Loc.F("Nya beställningar kommer om {0}.", Fmt.Duration(Math.Max(0, _s.State.nextOrderUnix - TimeService.UnixNow))));
            }
            var scroll = new ScrollView();
            scroll.AddToClassList("grow");
            w.Add(scroll);
            foreach (var order in _s.Orders.Orders.ToList())
            {
                var o = order;
                var card = Card();
                var nb = _s.Orders.Neighbor(o);
                if (nb != null)
                {
                    var who = Text(Loc.F("{0} vill ha:", nb.DisplayName), "subtitle");
                    who.style.color = Color.Lerp(nb.color, Color.black, 0.4f);
                    card.Add(who);
                }
                foreach (var item in o.items)
                {
                    var it = item;
                    var line = Text("", "text");
                    card.Add(line);
                    b.Add(() =>
                    {
                        int have = _s.Inventory.Count(it.resourceId);
                        line.text = $"{_s.Inventory.NameOf(it.resourceId)}  {have}/{it.amount}" + (have >= it.amount ? Loc.T("  (klart)") : "");
                    });
                }
                card.Add(Text(Loc.F("Belöning: {0} mynt, {1} XP", o.coins, o.xp), "small"));
                var row = Row();
                var deliver = Btn(Loc.T("Leverera"), () => Report(_s.Orders.Fulfil(o)), "btn", "btn-primary", "grow");
                row.Add(deliver);
                row.Add(Btn(Loc.T("Släng"), () => _s.Orders.Discard(o), "btn"));
                card.Add(row);
                b.Add(() => deliver.SetEnabled(_s.Orders.CanFulfil(o)));
                scroll.Add(card);
            }
        }

        void BuildSettings(VisualElement w)
        {
            WindowHeader(w, Loc.T("Inställningar"));
            var scroll = new ScrollView();
            scroll.AddToClassList("grow");
            w.Add(scroll);

            scroll.Add(Text(Loc.T("Grafik"), "subtitle"));
            var gfx = Row();
            var current = DeviceTier.Override;
            void Choice(string label, DeviceTier.Tier? tier)
            {
                var b = Btn(label, () =>
                {
                    DeviceTier.Override = tier;
                    DeviceTier.ApplySaved(_cam);
                    _dirtyWindow = true;
                }, "btn", "tab", "grow");
                if (current == tier) b.AddToClassList("tab-active");
                gfx.Add(b);
            }
            Choice(Loc.T("Automatisk"), null);
            Choice(Loc.T("Låg"), DeviceTier.Tier.Low);
            Choice(Loc.T("Mellan"), DeviceTier.Tier.Medium);
            Choice(Loc.T("Hög"), DeviceTier.Tier.High);
            scroll.Add(gfx);
            scroll.Add(Text(Loc.T("Låg sparar batteri och gör spelet smidigare på äldre telefoner."), "small"));

            scroll.Add(Text(Loc.T("Språk"), "subtitle"));
            var langs = Row();
            void Lang(string label, Loc.Lang lang)
            {
                var b = Btn(label, () =>
                {
                    if (Loc.Current == lang) return;
                    Loc.Set(lang);
                    if (_boot != null) _boot.Reload(); // bygger om allt UI på det nya språket
                }, "btn", "tab", "grow");
                if (Loc.Current == lang) b.AddToClassList("tab-active");
                langs.Add(b);
            }
            Lang("Svenska", Loc.Lang.Sv);
            Lang("English", Loc.Lang.En);
            scroll.Add(langs);

            scroll.Add(Text(Loc.T("Notiser"), "subtitle"));
            var notif = Row();
            var on = Btn(Loc.T("På"), () => { NotificationPlanner.Enabled = true; _dirtyWindow = true; }, "btn", "tab", "grow");
            var off = Btn(Loc.T("Av"), () => { NotificationPlanner.Enabled = false; _dirtyWindow = true; }, "btn", "tab", "grow");
            (NotificationPlanner.Enabled ? on : off).AddToClassList("tab-active");
            notif.Add(on);
            notif.Add(off);
            scroll.Add(notif);
            scroll.Add(Text(Loc.T("Påminnelser när blommor, varor och renoveringar är klara."), "small"));

            scroll.Add(Text(Loc.T("Konto och data"), "subtitle"));
            var links = Row();
            links.Add(Btn(Loc.T("Användarvillkor"), () => Application.OpenURL(_s.Config.termsUrl), "btn", "grow"));
            links.Add(Btn(Loc.T("Integritetspolicy"), () => Application.OpenURL(_s.Config.privacyUrl), "btn", "grow"));
            scroll.Add(links);
            var delete = Btn(_confirmDelete ? Loc.T("Tryck igen för att radera ALLT") : Loc.T("Radera min data och börja om"), () =>
            {
                if (!_confirmDelete) { _confirmDelete = true; _dirtyWindow = true; return; }
                Analytics.Event("data_deleted");
                if (_boot != null) _boot.ResetSaveAndReload();
            }, "btn", "btn-close");
            delete.style.width = StyleKeyword.Auto;
            scroll.Add(delete);
            scroll.Add(Text(Loc.T("Raderar sparfilen på den här enheten. (När inloggning finns raderas även molnkontot.)"), "small"));

            if (Application.isEditor || Debug.isDebugBuild)
                scroll.Add(Btn(Loc.T("Utvecklarverktyg (Debug)"), () => { _window = Window.Debug; _dirtyWindow = true; }, "btn"));

            scroll.Add(Text(Loc.F("Neil's Neighbor {0} · {1}", Application.version, Application.platform), "small"));
        }

        void BuildDebug(VisualElement w)
        {
            WindowHeader(w, Loc.T("Debug"));
            var grid = new VisualElement();
            grid.AddToClassList("wrap");
            w.Add(grid);
            grid.Add(Btn(Loc.T("+1 000 mynt"), () => _s.Wallet.Add(CurrencyType.Coins, 1000), "btn"));
            grid.Add(Btn(Loc.T("+100 diamanter"), () => _s.Wallet.Add(CurrencyType.Gems, 100), "btn"));
            grid.Add(Btn(Loc.T("+250 XP"), () => _s.Progression.AddXp(250), "btn"));
            grid.Add(Btn(Loc.T("+10 av varje vara"), () =>
            {
                foreach (var res in _s.Content.AllOf<ResourceDefinition>()) _s.Inventory.Add(res.Id, 10);
            }, "btn"));
            grid.Add(Btn(Loc.T("Spola fram 10 min"), () => { TimeService.DebugSkip(TimeSpan.FromMinutes(10)); _s.Tick(); }, "btn"));
            grid.Add(Btn(Loc.T("Spola fram 1 h"), () => { TimeService.DebugSkip(TimeSpan.FromHours(1)); _s.Tick(); }, "btn"));
            grid.Add(Btn(Loc.T("Klara alla uppdrag"), () =>
            {
                foreach (var q in _s.Quests.Active.ToList()) if (_s.Quests.IsComplete(q)) _s.Quests.Claim(q);
            }, "btn"));
            var fps = Text("", "small");
            w.Add(fps);
            _windowBinder.Add(() => fps.text = Loc.F("Grafiknivå: {0} · {1:0} FPS", DeviceTier.Current, 1f / Mathf.Max(0.0001f, Time.smoothDeltaTime)));
            w.Add(Btn(Loc.T("Ny sparfil (börja om)"), () => { if (_boot != null) _boot.ResetSaveAndReload(); }, "btn", "btn-close"));
        }

        // ---------- Dialogrutor ----------

        string CurrentModalKey()
        {
            if (_s.NeedsTerms) return "terms";
            if (_s.NeedsCharacter) return "character";
            if (_welcomeText != null) return "welcome";
            if (_levelUps.Count > 0) return "level:" + _levelUps.Peek();
            var intro = _s.Quests.NextUnseenIntro();
            if (intro != null) return "intro:" + intro.questId;
            if (_showDaily) return "daily";
            return null;
        }

        void RebuildModal(string key)
        {
            _shownModalKey = key;
            _modalBinder.Clear();
            _modalLayer.Clear();
            if (key == null) return;
            if (key == "terms") BuildTerms();
            else if (key == "character") BuildCharacterSelect();
            else if (key.StartsWith("level:")) BuildLevelUp(_levelUps.Peek());
            else if (key.StartsWith("intro:")) BuildIntro(_s.Quests.NextUnseenIntro());
            else if (key == "daily") BuildDaily();
            else if (key == "welcome") BuildWelcome();
        }

        VisualElement Dim()
        {
            var dim = new VisualElement();
            dim.AddToClassList("dim");
            _modalLayer.Add(dim);
            return dim;
        }

        /// <summary>Första start: villkor och integritetspolicy måste godkännas (krav för App Store och Google Play).</summary>
        void BuildTerms()
        {
            var dim = Dim();
            dim.AddToClassList("dim-soft");
            var m = Panel("modal", dim);
            m.Add(Text(Loc.T("Välkommen till Neil's Neighbor!"), "title"));
            m.Add(Text(Loc.T("Innan vi startar renoveringen av grannskapet behöver du godkänna våra användarvillkor och vår integritetspolicy."), "text"));
            var links = Row();
            links.Add(Btn(Loc.T("Läs villkoren"), () => Application.OpenURL(_s.Config.termsUrl), "btn", "grow"));
            links.Add(Btn(Loc.T("Integritetspolicy"), () => Application.OpenURL(_s.Config.privacyUrl), "btn", "grow"));
            m.Add(links);
            var accept = new Toggle(Loc.T("Jag är över 13 år och godkänner användarvillkoren."));
            accept.AddToClassList("check");
            m.Add(accept);
            var start = Btn(Loc.T("Börja spela!"), () =>
            {
                if (!accept.value) return;
                _s.AcceptTerms();
                _boot?.Save();
                _dirtyModal = true;
            }, "btn", "btn-primary", "btn-big");
            m.Add(start);
            _modalBinder.Add(() => start.SetEnabled(accept.value));
        }

        void BuildCharacterSelect()
        {
            var dim = Dim();
            dim.AddToClassList("dim-soft");
            var m = Panel("modal", dim);
            m.Add(Text(Loc.T("Vem flyttar in på Lindgatan?"), "title"));
            m.Add(Text(Loc.T("Välj din karaktär. Du kan inte byta senare."), "small"));
            var row = Row();
            row.Add(CharacterCard("neil", "Neil", Loc.T("Händig och nyfiken. Har drömt om ett eget hus med veranda."), new Color(0.43f, 0.71f, 1f)));
            row.Add(CharacterCard("sofia", "Sofia", Loc.T("Kreativ och full av idéer. Ser skönheten i varje grått hus."), new Color(1f, 0.56f, 0.72f)));
            m.Add(row);
        }

        VisualElement CharacterCard(string id, string name, string bio, Color color)
        {
            var card = Card();
            card.AddToClassList("grow");
            card.AddToClassList("character-card");
            var portrait = new Label(name.Substring(0, 1));
            portrait.AddToClassList("portrait");
            portrait.style.backgroundColor = color;
            card.Add(portrait);
            card.Add(Text(name, "title"));
            card.Add(Text(bio, "small"));
            card.Add(Btn(Loc.F("Spela som {0}", name), () =>
            {
                _s.ChooseCharacter(id);
                _boot?.Save();
                _dirtyModal = true;
                _dirtyQuests = true;
            }, "btn", "btn-primary"));
            return card;
        }

        void BuildLevelUp(int level)
        {
            var dim = Dim();
            var m = Panel("modal", dim);
            m.Add(Text(Loc.F("Nivå {0}!", level), "title"));
            var row = _s.Progression.RewardsFor(level);
            if (row != null) m.Add(Text(Loc.F("Belöning: {0} mynt, {1} diamanter", row.coinReward, row.gemReward), "text"));
            var unlocks = _s.Progression.UnlockNamesAt(level).Take(10).ToList();
            if (unlocks.Count > 0)
            {
                m.Add(Text(Loc.T("Nytt:"), "subtitle"));
                foreach (var n in unlocks) m.Add(Text("• " + n, "small"));
            }
            m.Add(Btn(Loc.T("Toppen!"), () => { _levelUps.Dequeue(); _dirtyModal = true; }, "btn", "btn-primary", "btn-big"));
        }

        void BuildIntro(QuestProgress q)
        {
            if (q == null) return;
            var def = _s.Quests.Def(q);
            var nb = def.neighbor;
            var dim = Dim();
            var box = Panel("dialog", dim);
            var portrait = new Label(nb != null && nb.DisplayName.Length > 0 ? nb.DisplayName.Substring(0, 1) : "?");
            portrait.AddToClassList("portrait");
            portrait.style.backgroundColor = nb != null ? nb.color : Color.gray;
            box.Add(portrait);
            var col = new VisualElement();
            col.AddToClassList("grow");
            col.Add(Text(nb != null ? nb.DisplayName : Loc.T("Granne"), "title"));
            col.Add(Text(def.DisplayName, "subtitle"));
            col.Add(Text(_s.Personalize(def.Intro), "text"));
            col.Add(Btn(Loc.T("Okej!"), () => { _s.Quests.MarkIntroSeen(q); _dirtyModal = true; }, "btn", "btn-primary", "btn-big"));
            box.Add(col);
        }

        void BuildWelcome()
        {
            var dim = Dim();
            var m = Panel("modal", dim);
            m.Add(Text(Loc.F("Välkommen tillbaka, {0}!", _s.PlayerName), "title"));
            m.Add(Text(_welcomeText, "text"));
            m.Add(Btn(Loc.T("Till gatan!"), () => { _welcomeText = null; _dirtyModal = true; }, "btn", "btn-primary", "btn-big"));
        }

        void BuildDaily()
        {
            var dim = Dim();
            var m = Panel("modal", dim);
            m.Add(Text(Loc.T("Dagens gåva"), "title"));
            var days = new VisualElement();
            days.AddToClassList("wrap");
            int today = _s.Daily.NextDay;
            for (int day = 1; day <= 7; day++)
            {
                string gems = _s.Daily.GemsFor(day) > 0 ? Loc.F("\n+{0} dia", _s.Daily.GemsFor(day)) : "";
                var box = new Label(Loc.F("Dag {0}\n{1} mynt{2}", day, _s.Daily.CoinsFor(day), gems));
                box.AddToClassList("day-box");
                if (day == today) box.AddToClassList("day-today");
                else if (day < today) box.AddToClassList("day-done");
                days.Add(box);
            }
            m.Add(days);
            m.Add(Text(Loc.T("Kom tillbaka varje dag för större gåvor. Missar du en dag börjar det om."), "small"));
            var row = Row();
            var claim = Btn(Loc.T("Hämta"), () => { Report(_s.Daily.Claim()); _showDaily = false; _dirtyModal = true; }, "btn", "btn-primary", "btn-big", "grow");
            row.Add(claim);
            row.Add(Btn(Loc.T("Senare"), () => { _showDaily = false; _dirtyModal = true; }, "btn"));
            m.Add(row);
            _modalBinder.Add(() => claim.SetEnabled(_s.Daily.CanClaim));
        }

        // ---------- Bubblor, pekare, meddelanden ----------

        void UpdateBubbles()
        {
            int used = 0;
            var panel = _root.panel;
            bool hide = _ia.CurrentMode != WorldInteraction.Mode.Idle || _shownModalKey != null;
            if (_cam != null && panel != null && !hide)
            {
                foreach (var o in _s.World.Objects)
                {
                    string text = null;
                    Action action = null;
                    var obj = o;
                    if (_paintMode)
                    {
                        if (o.renovation == null || !o.renovation.complete) continue;
                        text = Loc.T("Måla");
                        action = () => _ia.Select(obj.instanceId);
                    }
                    else if (o.build != null) text = Loc.F("Bygger {0}", Fmt.Duration(Timers.Remaining(o.build)));
                    else if (o.renovation?.active != null) text = Loc.F("Renoverar {0}", Fmt.Duration(Timers.Remaining(o.renovation.active)));
                    else if (_s.Production.ReadyCount(o) > 0) { text = Loc.F("Hämta ({0})", _s.Production.ReadyCount(o)); action = () => Report(_s.Production.Collect(obj)); }
                    else if (_s.Growth.CanHarvest(o)) { text = Loc.T("Skörda"); action = () => Report(_s.Growth.Harvest(obj)); }
                    else if (_s.Community.CanCollect(o)) { text = Loc.T("Hämta"); action = () => Report(_s.Community.Collect(obj)); }
                    else if (_s.Production.IsWorking(o)) text = Fmt.Duration(_s.Production.CurrentRemaining(o));
                    else if (o.renovation != null && !o.renovation.complete && _s.World.Def(o)?.unlockLevel > _s.Progression.Level)
                        text = Loc.F("Nivå {0}", _s.World.Def(o).unlockLevel);
                    else if (_s.Renovation.NeedsWork(o)) { text = Loc.T("Fortsätt"); action = () => _ia.BeginWork(obj.instanceId); }
                    else if (_s.Renovation.CanStartNext(o, out _)) { text = Loc.T("Renovera!"); action = () => _ia.Select(obj.instanceId); }
                    if (text == null || !_world.TryGetTop(o.instanceId, out var top)) continue;
                    var world = top + Vector3.up * 0.3f;
                    if (_cam.WorldToScreenPoint(world).z < 0) continue;
                    var pos = RuntimePanelUtils.CameraTransformWorldToPanel(panel, world, _cam);

                    if (used >= _bubbles.Count) _bubbles.Add(CreateBubble());
                    var slot = _bubbles[used++];
                    slot.action = action;
                    slot.button.text = text;
                    slot.button.pickingMode = action != null ? PickingMode.Position : PickingMode.Ignore;
                    slot.button.EnableInClassList("bubble-action", action != null);
                    slot.button.style.display = DisplayStyle.Flex;
                    slot.button.style.left = pos.x;
                    slot.button.style.top = pos.y;
                    slot.button.style.translate = new Translate(Length.Percent(-50), Length.Percent(-100));
                }
            }
            for (int i = used; i < _bubbles.Count; i++) _bubbles[i].button.style.display = DisplayStyle.None;
        }

        BubbleSlot CreateBubble()
        {
            var slot = new BubbleSlot();
            slot.button = new Button(() => slot.action?.Invoke());
            slot.button.AddToClassList("bubble");
            _bubbleLayer.Add(slot.button);
            return slot;
        }

        // ---------- Guiden ----------

        void BuildGuide()
        {
            _guide = new QuestGuide(_s, NearestClutter);
            _guidePanel = Panel("guide");
            _guideText = Text("", "guide-text");
            _guideText.AddToClassList("grow");
            _guidePanel.Add(_guideText);
            _guideButton = Btn("", RunGuideAction, "btn", "btn-primary");
            _guidePanel.Add(_guideButton);
        }

        void UpdateGuide()
        {
            // Fem gånger i sekunden räcker: texten innehåller bara nedräkningar i hela sekunder.
            if (Time.unscaledTime >= _nextGuideUpdate)
            {
                _nextGuideUpdate = Time.unscaledTime + 0.2f;
                _step = _guide.Current();
                if (_step != null)
                {
                    _guideText.text = _step.Action == GuideAction.Claim ? _step.Text : Loc.F("Nästa: {0}", _step.Text);
                    _guideButton.text = _step.Button ?? "";
                    Show(_guideButton, _step.Action != GuideAction.None);
                }
            }
            Show(_guidePanel, _step != null && _shownModalKey == null && _window == Window.None && !_paintMode &&
                              _ia.CurrentMode == WorldInteraction.Mode.Idle);
        }

        void RunGuideAction()
        {
            var step = _step;
            if (step == null) return;
            _nextGuideUpdate = 0f;
            switch (step.Action)
            {
                case GuideAction.Claim: Report(_s.Quests.Claim(step.Quest)); break;
                case GuideAction.Work: _ia.BeginWork(step.Target.instanceId); break;
                case GuideAction.OpenOrders: _window = Window.Orders; _dirtyWindow = true; break;
                case GuideAction.OpenShop:
                    _shopTab = Mathf.Max(0, Array.FindIndex(ShopTabs, t => t.cats.Contains(step.ShopItem.category)));
                    _shopHighlightId = step.ShopItem.Id;
                    _window = Window.Shop;
                    _dirtyWindow = true;
                    break;
                case GuideAction.Show:
                    var t = step.Target;
                    if (_cam != null && _cam.TryGetComponent<NG.CameraControl.IsoCameraController>(out var cam))
                        cam.GlideTo(_s.World.CellToWorld(_s.World.Def(t), t.x, t.y, t.rotation));
                    if (step.Select) _ia.Select(t.instanceId);
                    else _ia.ClearSelection();
                    break;
            }
        }

        // ---------- Skyltar i dimman ----------

        void BuildSigns()
        {
            _signs.Clear();
            foreach (var e in _s.Config.expansions)
            {
                if (_s.World.IsExpansionUnlocked(e)) continue;
                var area = e;
                var sign = Btn("", () => _ia.SelectExpansion(area), "btn", "area-sign");
                _bubbleLayer.Add(sign);
                _signs.Add((area, sign));
            }
        }

        void UpdateSigns()
        {
            var panel = _root.panel;
            bool hide = panel == null || _cam == null || _shownModalKey != null || _ia.CurrentMode != WorldInteraction.Mode.Idle;
            foreach (var (area, sign) in _signs)
            {
                bool visible = !hide && !_s.World.IsExpansionUnlocked(area);
                Show(sign, visible);
                if (!visible) continue;
                bool ready = _s.Progression.Level >= area.requiredLevel;
                sign.text = ready
                    ? Loc.F("{0}\nLås upp · {1} mynt", area.DisplayName, area.coinCost)
                    : Loc.F("{0}\nÖppnas på nivå {1}", area.DisplayName, area.requiredLevel);
                sign.EnableInClassList("area-sign-ready", ready);

                // Skylten står i områdets del närmast kartans mitt, så att den syns från gatan.
                const int inset = 8;
                var r = area.area;
                float cx = Mathf.Clamp(_s.Config.mapSize.x * 0.5f, r.xMin + inset, r.xMax - inset);
                float cy = Mathf.Clamp(_s.Config.mapSize.y * 0.5f, r.yMin + inset, r.yMax - inset);
                var world = _s.Config.MapOriginWorld + new Vector3(cx, 0f, cy) * NG.World.PlotGrid.CellSize;
                var pos = RuntimePanelUtils.CameraTransformWorldToPanel(panel, world, _cam);
                sign.style.left = pos.x;
                sign.style.top = pos.y;
                sign.style.translate = new Translate(Length.Percent(-50), Length.Percent(-50));
            }
        }

        /// <summary>"Här!" pekar på det som guiden handlar om.</summary>
        void UpdatePointer()
        {
            Show(_pointer, false);
            if (_step == null || _shownModalKey != null || _window != Window.None || _paintMode ||
                _ia.CurrentMode != WorldInteraction.Mode.Idle) return;

            Vector2 anchor;
            bool below = false;
            if (_step.Action == GuideAction.OpenShop) anchor = new Vector2(_buildButton.worldBound.center.x, _buildButton.worldBound.yMin);
            else if (_step.Action == GuideAction.OpenOrders) { anchor = new Vector2(_ordersButton.worldBound.center.x, _ordersButton.worldBound.yMax); below = true; }
            else if (_step.Action == GuideAction.Show || _step.Action == GuideAction.Work)
            {
                var o = _step.Target;
                if (_ia.SelectedId == o.instanceId || _cam == null || _root.panel == null) return;
                if (!_world.TryGetTop(o.instanceId, out var top)) return;
                var world = top + Vector3.up * 1.3f;
                if (_cam.WorldToScreenPoint(world).z < 0) return;
                anchor = RuntimePanelUtils.CameraTransformWorldToPanel(_root.panel, world, _cam);
            }
            else return;
            float bob = Mathf.Sin(Time.unscaledTime * 6f) * 6f;
            _pointer.style.display = DisplayStyle.Flex;
            _pointer.style.left = anchor.x;
            _pointer.style.top = anchor.y + (below ? 8 + bob : -8 + bob);
            _pointer.style.translate = new Translate(Length.Percent(-50), Length.Percent(below ? 0 : -100));
        }

        /// <summary>"+2 XP" som flyger upp och tonar bort där något hände i världen.</summary>
        void Float(Vector3 world, string text)
        {
            if (_floatLayer == null) return;
            var l = Text(text, "float-text");
            l.pickingMode = PickingMode.Ignore;
            _floatLayer.Add(l);
            _floats.Add((l, world, Time.unscaledTime));
        }

        void UpdateFloats()
        {
            const float duration = 1.1f;
            var panel = _root.panel;
            for (int i = _floats.Count - 1; i >= 0; i--)
            {
                var f = _floats[i];
                float t = (Time.unscaledTime - f.start) / duration;
                if (t >= 1f || panel == null || _cam == null)
                {
                    f.label.RemoveFromHierarchy();
                    _floats.RemoveAt(i);
                    continue;
                }
                var pos = RuntimePanelUtils.CameraTransformWorldToPanel(panel, f.world, _cam);
                f.label.style.left = pos.x;
                f.label.style.top = pos.y - 60f * t;
                f.label.style.opacity = t < 0.7f ? 1f : 1f - (t - 0.7f) / 0.3f;
                f.label.style.translate = new Translate(Length.Percent(-50), Length.Percent(-100));
            }
        }

        // ---------- Foto ----------

        /// <summary>Tar en bild av gatan utan UI och sparar den. (Dela till galleriet kräver ett mobilplugin senare.)</summary>
        void TakePhoto()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            Toast(Loc.T("Foto stöds inte i webbversionen än."));
#else
            StartCoroutine(PhotoRoutine());
#endif
        }

        System.Collections.IEnumerator PhotoRoutine()
        {
            _root.style.visibility = Visibility.Hidden;
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            _root.style.visibility = Visibility.Visible;
            string file = System.IO.Path.Combine(Application.persistentDataPath, $"Lindgatan_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            System.IO.File.WriteAllBytes(file, tex.EncodeToPNG());
            Destroy(tex);
            Toast(Loc.T("Bild sparad!"));
            Debug.Log($"[Foto] {file}");
        }

        /// <summary>Skräpet närmast mitten av skärmen. Det som göms bakom hus väljs bara om inget annat finns.</summary>
        PlacedObjectState NearestClutter(string definitionId)
        {
            if (_cam == null) return null;
            var center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            PlacedObjectState best = null;
            float bestDist = float.MaxValue;
            foreach (var x in _s.World.Objects)
            {
                if (definitionId == "*" ? !_s.World.IsClutter(x) : x.definitionId != definitionId) continue;
                var sp = _cam.WorldToScreenPoint(_s.World.CellToWorld(_s.World.Def(x), x.x, x.y, x.rotation));
                float dist = ((Vector2)sp - center).sqrMagnitude;
                if (Physics.Raycast(_cam.ScreenPointToRay(sp), out var hit, 1000f))
                {
                    var wo = hit.collider.GetComponentInParent<NG.World.WorldObject>();
                    if (wo != null && !_s.World.IsClutter(_s.World.Get(wo.InstanceId))) dist += 1e9f;
                }
                if (dist < bestDist) { bestDist = dist; best = x; }
            }
            return best;
        }

        void Toast(string text)
        {
            if (string.IsNullOrEmpty(text) || _toastLayer == null) return;
            var l = Text(text, "toast");
            l.pickingMode = PickingMode.Ignore;
            _toastLayer.Add(l);
            _toasts.Add((l, Time.unscaledTime + 2.8f));
        }

        void UpdateToasts()
        {
            for (int i = _toasts.Count - 1; i >= 0; i--)
            {
                if (_toasts[i].until > Time.unscaledTime) continue;
                _toasts[i].label.RemoveFromHierarchy();
                _toasts.RemoveAt(i);
            }
        }

        void Report(Result r)
        {
            if (!r.Ok) Toast(r.Reason);
        }

        // ---------- Byggstenar ----------

        VisualElement Layer(string name)
        {
            var l = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            l.style.position = Position.Absolute;
            l.style.left = 0; l.style.right = 0; l.style.top = 0; l.style.bottom = 0;
            _root.Add(l);
            return l;
        }

        VisualElement Panel(string cls, VisualElement parent = null)
        {
            var p = new VisualElement();
            p.AddToClassList("panel");
            p.AddToClassList(cls);
            (parent ?? _root).Add(p);
            return p;
        }

        static VisualElement Card()
        {
            var c = new VisualElement();
            c.AddToClassList("card");
            return c;
        }

        static VisualElement Chip(VisualElement parent)
        {
            var c = new VisualElement();
            c.AddToClassList("chip");
            parent.Add(c);
            return c;
        }

        static VisualElement Dot(string cls)
        {
            var d = new VisualElement();
            d.AddToClassList(cls);
            return d;
        }

        static VisualElement Row()
        {
            var r = new VisualElement();
            r.AddToClassList("row");
            return r;
        }

        static Label Text(string text, string cls)
        {
            var l = new Label(text);
            l.AddToClassList(cls);
            return l;
        }

        static Button Btn(string text, Action onClick, params string[] classes)
        {
            var b = new Button(onClick) { text = text };
            foreach (var c in classes) b.AddToClassList(c);
            return b;
        }

        VisualElement Header(string title, Action onClose)
        {
            var row = Row();
            var t = Text(title, "title");
            t.AddToClassList("grow");
            row.Add(t);
            row.Add(Btn("X", onClose, "btn", "btn-close"));
            return row;
        }

        static VisualElement ProgressBar(Func<float> progress, Binder binder, string extraClass = null)
        {
            var bg = new VisualElement();
            bg.AddToClassList("bar");
            if (extraClass != null) bg.AddToClassList(extraClass);
            var fill = new VisualElement();
            fill.AddToClassList("bar-fill");
            bg.Add(fill);
            binder.Add(() => fill.style.width = Length.Percent(Mathf.Clamp01(progress()) * 100f));
            return bg;
        }

        Button SpeedUp(Func<int> gems, Func<Result> action, Binder binder)
        {
            var b = Btn("", () => Report(action()), "btn", "btn-gem");
            binder.Add(() =>
            {
                int g = gems();
                b.text = g <= 0 ? Loc.T("Gör klart (gratis)") : Loc.F("Snabba på ({0} diamanter)", g);
            });
            return b;
        }
    }
}
