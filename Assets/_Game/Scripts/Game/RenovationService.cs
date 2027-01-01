using NG.Core;
using NG.Data;
using NG.State;
using UnityEngine;

namespace NG.Game
{
    /// <summary>
    /// Husens renovering: Phase0_Decayed -> Phase1_Repaired -> Phase2_Painted -> Phase3_Decorated.
    /// Varje fas: betala (StartNext) -> spelaren gör arbetet själv (World/RenovationWork) -> FinishWork startar tiden.
    /// Den som jobbar själv får kortare tid (GameConfig.handWorkTimeFactor); annars gör hantverkarna allt på full tid. När sista fasen är klar låses huset i full färg
    /// för gott, och allt grått inom GameConfig.restoreRadius får också tillbaka färgen.
    /// </summary>
    public sealed class RenovationService
    {
        /// <summary>Hur grått ett orenoverat hus är efter 0, 1, 2 ... klara faser.</summary>
        static readonly float[] DecayByPhase = { 1f, 0.7f, 0.4f, 0.2f };

        readonly GameSession _s;
        public RenovationService(GameSession s) { _s = s; }

        public RenovatableDefinition Def(PlacedObjectState o) => _s.World.Def(o) as RenovatableDefinition;

        public bool IsRenovatable(PlacedObjectState o) => o?.renovation != null && Def(o) != null;

        public bool IsComplete(PlacedObjectState o) => o?.renovation == null || o.renovation.complete;

        public bool IsInProgress(PlacedObjectState o) => o?.renovation?.active != null;

        /// <summary>Betalt, men arbetet är inte gjort än.</summary>
        public bool NeedsWork(PlacedObjectState o) => o?.renovation != null && o.renovation.paid && NextPhase(o) != null;

        public int PhaseCount(PlacedObjectState o) => Def(o)?.phases.Length ?? 0;

        /// <summary>Nästa fas som kan startas, eller null om huset är klart eller en fas pågår.</summary>
        public RenovationPhase NextPhase(PlacedObjectState o)
        {
            var def = Def(o);
            if (def == null || IsComplete(o) || IsInProgress(o)) return null;
            int i = o.renovation.phase;
            return i >= 0 && i < def.phases.Length ? def.phases[i] : null;
        }

        /// <summary>Barnobjektet i modellen som ska synas just nu.</summary>
        public string CurrentVariant(PlacedObjectState o)
        {
            var def = Def(o);
            if (def == null) return null;
            int phase = o.renovation.phase;
            if (phase <= 0) return def.decayedVariant;
            return def.phases[Mathf.Clamp(phase - 1, 0, def.phases.Length - 1)].variantName;
        }

        /// <summary>Gråhet för vyn: 0 när huset är klart, annars enligt DecayByPhase.</summary>
        public float CurrentDecay(PlacedObjectState o)
        {
            if (IsComplete(o)) return 0f;
            int phase = Mathf.Clamp(o.renovation.phase, 0, DecayByPhase.Length - 1);
            // När arbetet är gjort syns det direkt: halvvägs till nästa fas.
            return IsInProgress(o) && phase + 1 < DecayByPhase.Length
                ? (DecayByPhase[phase] + DecayByPhase[phase + 1]) * 0.5f
                : DecayByPhase[phase];
        }

        public bool CanStartNext(PlacedObjectState o, out string reason)
        {
            reason = null;
            var def = Def(o);
            var next = NextPhase(o);
            if (def == null || next == null) { reason = IsInProgress(o) ? Loc.T("Renovering pågår redan.") : Loc.T("Huset är redan klart."); return false; }
            if (o.renovation.paid) { reason = Loc.T("Gör klart arbetet på huset först."); return false; }
            if (_s.Progression.Level < def.unlockLevel) { reason = Loc.F("Kräver nivå {0}.", def.unlockLevel); return false; }
            if (_s.Wallet.Get(next.cost.currency) < next.cost.amount) { reason = Loc.F("Behöver {0} {1}.", next.cost.amount, WalletService.Name(next.cost.currency)); return false; }
            if (!_s.Inventory.Has(next.materials)) { reason = Loc.F("Behöver {0}.", InventoryService.Format(next.materials)); return false; }
            return true;
        }

        public Result StartNext(PlacedObjectState o)
        {
            if (!CanStartNext(o, out var reason)) return Result.Fail(reason);
            var next = NextPhase(o);
            _s.Wallet.TrySpend(next.cost.currency, next.cost.amount);
            _s.Inventory.TryRemove(next.materials);
            o.renovation.paid = true;
            o.renovation.workStage = 0;
            EventBus.Publish(new ObjectChanged(o.instanceId, false));
            return Result.Success;
        }

        /// <summary>Sekunder tills fasen är klar efter arbetet.</summary>
        public int WaitSeconds(RenovationPhase phase, bool byHand) =>
            byHand ? Mathf.CeilToInt(phase.durationSec * _s.Config.handWorkTimeFactor) : phase.durationSec;

        /// <summary>Arbetet är gjort (byHand) eller lämnat till hantverkarna. Nu börjar tiden gå.</summary>
        public Result FinishWork(PlacedObjectState o, bool byHand)
        {
            if (!NeedsWork(o)) return Result.Fail(Loc.T("Inget arbete att göra här just nu."));
            var phase = NextPhase(o);
            o.renovation.paid = false;
            o.renovation.workStage = 0;
            o.renovation.active = Timers.StartNow(WaitSeconds(phase, byHand));
            EventBus.Publish(new ObjectChanged(o.instanceId, true));
            Tick(); // faser med 0 sekunder blir klara direkt
            return Result.Success;
        }

        /// <summary>Färgen man valde när man målade. Bara gratis, upplåsta fasader. Null = originalfärgen.</summary>
        public void ChooseFacade(PlacedObjectState o, FacadeDefinition f)
        {
            if (f != null && (!IsFacadeUnlocked(f) || f.coinCost > 0)) return;
            o.renovation.facadeId = f != null ? f.Id : null;
            o.renovation.paintHex = f != null ? ColorUtility.ToHtmlStringRGB(f.color) : null;
        }

        public int SpeedUpCost(PlacedObjectState o) =>
            IsInProgress(o) ? TimeService.SpeedUpGemCost(Timers.Remaining(o.renovation.active)) : 0;

        public Result SpeedUp(PlacedObjectState o)
        {
            if (!IsInProgress(o)) return Result.Fail(Loc.T("Ingen renovering pågår."));
            if (!_s.Wallet.TrySpend(CurrencyType.Gems, SpeedUpCost(o))) return Result.Fail(Loc.T("Inte tillräckligt med diamanter."));
            Timers.Finish(o.renovation.active);
            Tick();
            return Result.Success;
        }

        public bool AllHousesComplete()
        {
            bool any = false;
            foreach (var o in _s.World.Objects)
            {
                if (o.renovation == null) continue;
                any = true;
                if (!o.renovation.complete) return false;
            }
            return any;
        }

        /// <summary>Alla hus klara: gatan, trottoarerna, lyktorna och de stora träden får färg för gott.</summary>
        void RestoreStreet()
        {
            bool any = false;
            foreach (var o in _s.World.Objects)
            {
                if (!o.decayed) continue;
                o.decayed = false;
                o.restoreWithStreet = false;
                if (_s.World.Def(o) is PlantDefinition plant && o.growth == null)
                    o.growth = Timers.StartNow(plant.growTimeSec);
                EventBus.Publish(new ObjectChanged(o.instanceId, true));
                any = true;
            }
            if (any) GameSession.Message(Loc.T("Hela gatan lyser i färg! Lindgatan är tillbaka."));
        }

        // ---------- Fasader ----------

        /// <summary>Alla fasader för huset, upplåsta först.</summary>
        public System.Collections.Generic.IEnumerable<FacadeDefinition> Facades(PlacedObjectState o)
        {
            foreach (var f in _s.Content.AllOf<FacadeDefinition>())
                if (f.house != null && f.house.Id == o.definitionId) yield return f;
        }

        public bool IsFacadeUnlocked(FacadeDefinition f) => f != null && f.unlockLevel <= _s.Progression.Level;

        public Result SetFacade(PlacedObjectState o, FacadeDefinition f)
        {
            if (!IsComplete(o) || o.renovation == null) return Result.Fail(Loc.T("Renovera klart huset först."));
            if (f == null)
            {
                o.renovation.facadeId = null;
                o.renovation.paintHex = null;
                EventBus.Publish(new ObjectChanged(o.instanceId, false));
                return Result.Success;
            }
            if (!IsFacadeUnlocked(f)) return Result.Fail(Loc.F("Låses upp på nivå {0}.", f.unlockLevel));
            if (o.renovation.facadeId == f.Id) return Result.Success;
            if (!_s.Wallet.TrySpend(CurrencyType.Coins, f.coinCost)) return Result.Fail(Loc.T("Inte tillräckligt med mynt."));
            o.renovation.facadeId = f.Id;
            o.renovation.paintHex = ColorUtility.ToHtmlStringRGB(f.color);
            EventBus.Publish(new ObjectChanged(o.instanceId, true));
            return Result.Success;
        }

        /// <summary>Målarfärg på ett färdigt hus. Null = originalfärgen.</summary>
        public Result SetPaint(PlacedObjectState o, Color? color)
        {
            if (!IsComplete(o) || o.renovation == null) return Result.Fail(Loc.T("Renovera klart huset först."));
            o.renovation.paintHex = color.HasValue ? ColorUtility.ToHtmlStringRGB(color.Value) : null;
            EventBus.Publish(new ObjectChanged(o.instanceId, false));
            return Result.Success;
        }

        public void Tick()
        {
            foreach (var o in _s.World.Objects)
            {
                if (o.renovation?.active == null || !Timers.IsDone(o.renovation.active)) continue;
                FinishPhase(o);
            }
        }

        void FinishPhase(PlacedObjectState o)
        {
            var def = Def(o);
            o.renovation.active = null;
            o.renovation.phase++;
            if (def != null && o.renovation.phase - 1 < def.phases.Length)
            {
                int xp = def.phases[o.renovation.phase - 1].xpReward;
                _s.Progression.AddXp(xp);
                _s.Float(o, Loc.F("+{0} XP", xp));
            }

            if (def == null || o.renovation.phase >= def.phases.Length)
            {
                o.renovation.complete = true;
                o.decayed = false;
                RestoreAround(o);
                if (AllHousesComplete()) RestoreStreet();
                EventBus.Publish(new ObjectChanged(o.instanceId, true));
                EventBus.Publish(new RenovationCompleted(o.instanceId));
                Analytics.Event("house_renovated", "house", o.definitionId, "level", _s.Progression.Level);
                GameSession.Message(Loc.F("{0} är färdigrenoverat!", def?.DisplayName ?? "Huset"));
            }
            else
            {
                EventBus.Publish(new ObjectChanged(o.instanceId, true));
            }
        }

        /// <summary>Allt grått nära huset får tillbaka färgen för gott (trädgård, staket, träd).</summary>
        void RestoreAround(PlacedObjectState house)
        {
            var center = _s.World.CellToWorld(_s.World.Def(house), house.x, house.y, house.rotation);
            float r2 = _s.Config.restoreRadius * _s.Config.restoreRadius;
            foreach (var o in _s.World.Objects)
            {
                if (!o.decayed || o == house || o.restoreWithStreet) continue;
                var pos = _s.World.CellToWorld(_s.World.Def(o), o.x, o.y, o.rotation);
                if ((pos - center).sqrMagnitude > r2) continue;
                o.decayed = false;
                if (_s.World.Def(o) is PlantDefinition plant && o.growth == null)
                    o.growth = Timers.StartNow(plant.growTimeSec);
                EventBus.Publish(new ObjectChanged(o.instanceId, true));
            }
        }
    }
}
