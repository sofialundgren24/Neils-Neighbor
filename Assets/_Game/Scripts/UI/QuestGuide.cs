using System;
using System.Linq;
using NG.Core;
using NG.Data;
using NG.Game;
using NG.State;

namespace NG.UI
{
    public enum GuideAction { None, Show, OpenShop, OpenOrders, Claim, Work }

    /// <summary>Vad spelaren ska göra just nu: en mening, en knapp och vad pekaren ska peka på.</summary>
    public sealed class GuideStep
    {
        public string Text;
        public string Button;
        public GuideAction Action;
        public PlacedObjectState Target; // Show: flytta kameran hit
        public bool Select;              // Show: markera också objektet så att dess ruta öppnas
        public PlaceableDefinition ShopItem;
        public QuestProgress Quest;
    }

    /// <summary>
    /// Räknar ut nästa steg från uppdragen och spelets tillstånd. Räcker inte pengarna, saknas en vara eller
    /// växer något fortfarande, så säger guiden det i stället för att bara upprepa målet.
    /// Allt utseende ligger i GameUI. Nya uppdrag i quests.csv får guidning automatiskt.
    /// </summary>
    public sealed class QuestGuide
    {
        readonly GameSession _s;
        readonly Func<string, PlacedObjectState> _nearestClutter;

        /// <param name="nearestClutter">Närmaste synliga skräp av en sort ("*" = alla). Kräver kameran, så GameUI svarar.</param>
        public QuestGuide(GameSession s, Func<string, PlacedObjectState> nearestClutter)
        {
            _s = s;
            _nearestClutter = nearestClutter;
        }

        public GuideStep Current()
        {
            var done = _s.Quests.Active.FirstOrDefault(_s.Quests.IsComplete);
            if (done != null)
                return new GuideStep
                {
                    Text = Loc.F("Klart: {0}!", _s.Quests.Def(done).DisplayName),
                    Button = Loc.T("Hämta belöning"), Action = GuideAction.Claim, Quest = done
                };

            foreach (var q in _s.Quests.Active)
            {
                var def = _s.Quests.Def(q);
                if (def == null) continue;
                for (int i = 0; i < def.objectives.Length; i++)
                {
                    int have = _s.Quests.Progress(q, i);
                    if (have < def.objectives[i].amount) return For(def.objectives[i], have);
                }
            }

            int level = _s.Quests.NextQuestLevel();
            if (level <= 0) return null;
            return ToOrders(Loc.F("Nästa uppdrag kommer på nivå {0}. Leverera varor för att få XP.", level));
        }

        GuideStep For(QuestObjective o, int have)
        {
            string count = $" ({have}/{o.amount})";
            switch (o.type)
            {
                case ObjectiveType.Clear: return Clear(o.targetId, count);
                case ObjectiveType.Renovate: return Renovate(o.targetId);
                case ObjectiveType.Own:
                    return _s.Content.TryGet<PlaceableDefinition>(o.targetId, out var def) ? Build(def, count) : null;
                case ObjectiveType.Harvest: return Harvest(o.targetId, count);
                case ObjectiveType.Produce:
                case ObjectiveType.Collect: return Get(o.targetId, count);
                case ObjectiveType.Deliver:
                    return ToOrders(_s.Orders.Orders.Any(_s.Orders.CanFulfil)
                        ? Loc.T("Öppna Grannskapstavlan och tryck på Leverera") + count
                        : Loc.T("Öppna Grannskapstavlan och se vilka varor grannarna vill ha") + count);
                case ObjectiveType.ReachLevel:
                    return ToOrders(Loc.F("Nå nivå {0}: leverera varor och renovera för att få XP", o.amount));
                default: return null;
            }
        }

        GuideStep Clear(string id, string count)
        {
            string text;
            if (id == "*") text = Loc.T("Dra fingret över ogräs och torra plättar");
            else if (_s.Content.TryGet<ClutterDefinition>(id, out var c) && c.action == ClutterAction.Water)
                text = Loc.T("Vattna: dra fingret över de orange, torra plättarna");
            else text = Loc.T("Rensa: dra fingret över ogräset");
            return Show(text + count, _nearestClutter(id));
        }

        GuideStep Renovate(string houseId)
        {
            var house = _s.World.Objects.FirstOrDefault(o => o.definitionId == houseId && o.renovation != null);
            if (house == null) return null;
            string name = _s.World.Def(house).DisplayName;
            if (house.renovation.active != null)
                return Show(Loc.F("{0} renoveras. Klart om {1}", name, Fmt.Duration(Timers.Remaining(house.renovation.active))), house);
            if (_s.Renovation.NeedsWork(house))
                return new GuideStep
                {
                    Text = Loc.F("Fortsätt arbeta på {0}", name), Target = house,
                    Button = Loc.T("Fortsätt"), Action = GuideAction.Work
                };
            return _s.Renovation.CanStartNext(house, out var reason)
                ? Show(Loc.F("Tryck på {0} och välj Renovera", name), house, select: true)
                : Show(Loc.F("Renovera {0}: {1}", name, reason), house, select: true);
        }

        GuideStep Build(PlaceableDefinition def, string count)
        {
            var site = _s.World.Objects.FirstOrDefault(o => o.definitionId == def.Id && o.build != null);
            if (site != null)
                return Show(Loc.F("{0} byggs. Klart om {1}", def.DisplayName, Fmt.Duration(Timers.Remaining(site.build))), site);
            return new GuideStep
            {
                Text = _s.World.CanBuy(def, out var reason)
                    ? Loc.F("Tryck på Bygg och välj {0}", def.DisplayName) + count
                    : Loc.F("Bygg {0}: {1} Skörda och leverera för att få mer.", def.DisplayName, reason),
                Button = Loc.T("Öppna Bygg"), Action = GuideAction.OpenShop, ShopItem = def
            };
        }

        /// <summary>Få tag på en vara: tillverka den om det finns ett recept, annars skörda den.</summary>
        GuideStep Get(string resourceId, string count)
        {
            var recipe = _s.Content.AllOf<RecipeDefinition>()
                .FirstOrDefault(r => r.output.resource != null && r.output.resource.Id == resourceId);
            if (recipe == null) return Harvest(resourceId, count);

            var shopDef = _s.Content.AllOf<ProductionDefinition>().FirstOrDefault(d => d.recipes.Contains(recipe));
            if (shopDef == null) return null;
            var shop = _s.World.Objects.FirstOrDefault(o => o.definitionId == shopDef.Id);
            if (shop == null || shop.build != null) return Build(shopDef, "");
            if (_s.Production.ReadyCount(shop) > 0)
                return Show(Loc.F("Tryck på Hämta vid {0}", shopDef.DisplayName) + count, shop);
            if (_s.Production.IsWorking(shop))
                return Show(Loc.F("{0} arbetar. Klart om {1}", shopDef.DisplayName, Fmt.Duration(_s.Production.CurrentRemaining(shop))), shop);
            foreach (var input in recipe.inputs)
            {
                int have = _s.Inventory.Count(input.resource.Id);
                if (have < input.amount) return Get(input.resource.Id, $" ({have}/{input.amount})");
            }
            return Show(Loc.F("Tryck på {0} och gör {1}", shopDef.DisplayName, recipe.DisplayName) + count, shop, select: true);
        }

        GuideStep Harvest(string resourceId, string count)
        {
            bool Gives(PlantDefinition p) =>
                p != null && p.IsHarvestable && (resourceId == "*" || p.harvest.resource.Id == resourceId);

            var plants = _s.World.Objects
                .Where(o => !o.decayed && o.build == null && Gives(_s.World.Def(o) as PlantDefinition)).ToList();
            var ripe = plants.FirstOrDefault(_s.Growth.CanHarvest);
            if (ripe != null)
                return Show(Loc.F("Skörda: dra fingret över {0}", _s.World.Def(ripe).DisplayName) + count, ripe);
            var growing = plants.Where(_s.Growth.IsGrowing).OrderBy(o => Timers.Remaining(o.growth)).FirstOrDefault();
            if (growing != null)
                return Show(Loc.F("{0} växer. Klart om {1}", _s.World.Def(growing).DisplayName,
                    Fmt.Duration(Timers.Remaining(growing.growth))) + count, growing);
            var buy = _s.Content.AllOf<PlantDefinition>().Where(p => p.inShop && Gives(p)).OrderBy(p => p.unlockLevel).FirstOrDefault();
            return buy != null ? Build(buy, "") : null;
        }

        static GuideStep Show(string text, PlacedObjectState target, bool select = false) => new GuideStep
        {
            Text = text, Target = target, Select = select,
            Button = target != null ? Loc.T("Visa mig") : null,
            Action = target != null ? GuideAction.Show : GuideAction.None
        };

        static GuideStep ToOrders(string text) =>
            new GuideStep { Text = text, Button = Loc.T("Öppna tavlan"), Action = GuideAction.OpenOrders };
    }
}
