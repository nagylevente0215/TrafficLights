using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation
{
    public struct CustomStateMachine
    {
        // V442.76: Dynamic Phase Durations — INTEGRAL-BASIERTE PROPORTIONALVERTEILUNG
        //
        // V442.74: Externales totalCycle (Befund 3A/3D), 90s-Cap (3D), Multiplier-Fix,
        //          m_DynPhaseRound (3C/3E), saubere Deaktivierung (3F).
        // V442.75: Binaere Ped-Klassifizierung entfernt, PED_FLOOR, Modi-Tuning.
        // V442.76: KERN-UMBAU "vom Schnappschuss zum Integral" (Zessons-Testrunde-Befund:
        //          nur Ped-lastige Phasen bewegten sich, Fahrzeug-Phasen tot).
        //          Bewiesene Ursachen der V442.75-Blindheit:
        //          (a) AverageCarFlow() ist fuer inaktive Phasen strukturell 0 — CalculateFlow
        //              shiftet JEDEN Tick x->y->z (x=0) und akkumuliert nur fuer die aktive
        //              Gruppe; nach ~3 Ticks Rot ist die Flow-Historie leer.
        //          (b) m_CarLaneOccupied (wartende Auto-Zufahrten) fehlte in der Load-Formel.
        //          (c) Die Berechnung sah nur den EINEN Tick des Countdown-Ablaufs — welche
        //              Phase da gruen war, dominierte die Verteilung per Lotterie.
        //          (d) m_MaximumDuration wurde ignoriert: Targets ueber User-Max wurden nie
        //              gelebt (Timer bricht bei Max ab) und die UI-Anzeige klebte am Max.
        //          Jetzt: AccumulateDynPhaseDemand integriert Bedarf (inkl. CarLaneOccupied)
        //          und Durchsatz JEDEN Tick ueber das gesamte Fenster; die Verteilung rechnet
        //          auf load = Durchsatzrate (FlowAccum/GreenTicks) + mittlerer Andrang
        //          (DemandAccum/windowTicks), respektiert User-Max und verteilt geclamptes
        //          Restbudget in einem 2. Pass auf ungeclampte Phasen.
        //
        // Mode determines EMA alpha + update interval.
        // V442.81 EINHEITEN-WAHRHEIT [SICHER, Decomp]: 1 TL-Tick = 64 Sim-Frames
        // (TrafficLightSystem.cs:731-750: interval 4 x 16 update groups); die Sim laeuft
        // bei Speed 1 mit 60 Frames/Realsekunde (SimulationSystem.cs:238: floor(timer*60));
        // 1 Ingame-Tag = 262144 Frames (TimeSystem.cs:18). Daraus:
        //   1 TL-Tick = 64/60 ≈ 1,07 s REAL  (deshalb liest sich m_Timer quasi in Sekunden)
        //   1 Ingame-Tag ≈ 73 min real; 1 Ingame-Stunde ≈ 3 min real.
        // (Die frueheren "~4s/Tick"- und "~40/20/7-min"-Angaben beruhten auf einer
        // falschen 16-fps-Annahme — Faktor ~3,7 zu gross.)
        // V442.85: KERN-UMBAU "vom Tick-Fenster zum ZYKLUS-Fenster" (Zessons-Testrunde
        //          V442.84, Befunde [2]+[3]):
        //          (a) Die Tick-Fenster (100-600 Ticks) konnten KUERZER sein als ein
        //              realer Kreuzungszyklus — Phasen ohne Gruenanteil im Fenster hatten
        //              flowRate 0, die Anteile hingen vom zufaelligen Fenster-Anschnitt
        //              ab (bei Precise fast immer). Jetzt zaehlt das Fenster PHASEN-STARTS
        //              (m_DynPhaseWindowChanges, Beginning->Ongoing): Berechnung erst,
        //              wenn phaseCount x DynPhaseCyclesPerWindow Starts beobachtet sind
        //              — jede Phase hatte garantiert ihren Gruenanteil im Integral.
        //          (b) m_TargetDurationMultiplier war als Konsum-Faktor ein Deckel-Killer
        //              (76s-Phase lief auf 266s); V442.85 machte ihn zum Verteilungs-
        //              Gewicht. V442.90 (Zessons-Entscheid "entweder Slider ODER
        //              Automatik") geht weiter: AUTOMATIC TAKEOVER — bei Aktivierung
        //              werden Min/Max/Mult je Phase in m_Saved* gesichert und auf das
        //              Automatik-Band neutralisiert (Min 8s / Max 90s / Mult 1.0,
        //              Target-Basis 20s); die Slider sind im UI gesperrt; bei
        //              Deaktivierung wird der Snapshot wiederhergestellt. Damit ist
        //              die Gewichts-Maschinerie tot und ZURUECKGEBAUT — die Verteilung
        //              rechnet wieder auf purem load. Der Rahmen [8, 90] (PED_FLOOR 12
        //              fuer Fussgaengerphasen) gilt end-to-end.
        //          (c) Kalibrier-Boost: die ersten DynPhaseCalibrationRounds(mode) Runden
        //              laufen im 1-Zyklus-Fenster mit alpha 0.5 (Runde 1 springt) — V443.7:
        //              Kalibrierungsdauer jetzt MODUS-ABHAENGIG (Praezise 1, Standard 2,
        //              Grob 3; Praezise-Normal-Betrieb = identisch zum Boost => kein Sinn
        //              in redundanten Boost-Runden). Der User sieht sofort den Unterschied.
        //          Modus = Reaktionstempo (Zyklen pro Fenster + EMA-Alpha):
        //   1 (Grob):     4 Zyklen/Fenster, alpha=0.40 — ruhig, ~5 Anpassungen bis 90%
        //   2 (Standard): 3 Zyklen/Fenster, alpha=0.45 — ~4 Anpassungen bis 90%
        //   3 (Praezise): 1 Zyklus/Fenster,  alpha=0.50 — jeder Umlauf justiert, ~4 bis 90%
        // V443.1 [4] (Zessons-Testrunde "Grob/Standard justieren nicht"): Die alte
        // Staffel (0.25/0.35) daempfte DOPPELT — das laengere Fenster mittelt bereits
        // staerker (Integral-Varianz sinkt mit der Zyklenzahl), die niedrige Alpha war
        // eine zweite Rauschbremse obendrauf: Grob war pro ZYKLUS 8x traeger als
        // Praezise (0.25/4 vs. 0.50/1) und wirkte tot. Eine laengere Messung ist die
        // VERTRAUENSWUERDIGERE — sie darf staerker uebernommen werden; die Modi
        // differenzieren weiter klar ueber die Fensterlaenge (Reaktionszeit auf einen
        // Lastwechsel: Grob ~20, Standard ~12, Praezise ~4 Zyklen bis 90%).
        // Reale Dauer skaliert mit der ZYKLUSLAENGE der Kreuzung (60s-Zyklus, Speed 1:
        // Praezise ~1 min/Anpassung, Standard ~3 min, Grob ~4 min).
        // After Save/Load, activation, mode change or structural phase edit the window
        // is marked DIRTY (m_DynPhaseWindowDirty): the next tick zeroes accumulators +
        // counters and a clean window starts (no calculation on stale/mixed integrals).

        // V442.90: Automation band — class-level so the takeover/restore helpers and
        // the calculation share ONE formula source (was method-local DYNPHASE_MAX).
        private const float DYNPHASE_MAX = 90f;         // hard cap per phase while automated
        private const float DYNPHASE_AUTO_MIN = 8f;     // automation minimum per phase (also budget floor)
        private const float DYNPHASE_AUTO_TARGET = 20f; // neutral starting duration on takeover (Zessons-Basiswert)

        /// <summary>
        /// V446.0 (Audit K1): FORMEL-QUELLE fuer die Uebernahme EINER Phase in das Automatik-Band — Snapshot der
        /// User-Werte nach m_Saved*, Snapshot-Bit setzen, Min/Max/Mult auf 8/90/1.0 neutralisieren, Target auf die
        /// 20-s-Basis, Rundendiagnose nullen. Vorher stand derselbe Block ZWEIMAL: in DynPhaseTakeoverPhases und im
        /// Unlock-Zweig des Phasen-Lock-Toggles (UISystem.UIBindings CallUpdateCustomPhaseData) — dort mit HART
        /// kodierten 8/90/1f/20f neben Kommentaren "DYNPHASE_AUTO_MIN" usw.; eine Aenderung der Konstanten hier
        /// haette die UI-Seite stillschweigend abgehaengt. Der Aufrufer entscheidet, OB die Phase uebernommen wird
        /// (Lock-Bit, vorhandener Snapshot) — die Methode ist die reine Wert-Transformation. Burst-vertraeglich.
        /// </summary>
        public static void DynPhaseTakeoverPhase(ref CustomPhaseData phase)
        {
            phase.m_SavedMinimumDuration = phase.m_MinimumDuration;
            phase.m_SavedMaximumDuration = phase.m_MaximumDuration;
            phase.m_SavedTargetDurationMultiplier = phase.m_TargetDurationMultiplier;
            phase.m_Options |= CustomPhaseData.Options.HasDynPhaseSnapshot;
            phase.m_MinimumDuration = (ushort)DYNPHASE_AUTO_MIN;
            phase.m_MaximumDuration = (ushort)DYNPHASE_MAX;
            phase.m_TargetDurationMultiplier = 1f;
            phase.m_TargetDuration = DYNPHASE_AUTO_TARGET;
            // V442.96: Zero the last-round diagnostics on a FRESH takeover — they
            // survive deactivation (deliberately not serialized but also never
            // cleared) and fed the UI "Letzte Anpassung" chips with deltas from
            // the PREVIOUS activation (Zessons-Testrunde: round-0 log showed
            // stale d/flow/dem next to the neutral 20s targets).
            DynPhaseClearRoundDiagnostics(ref phase);
        }

        /// <summary>
        /// V446.0 (Audit K1): FORMEL-QUELLE fuer die Rueckgabe EINER Phase an den User — Min/Max/Mult aus m_Saved*,
        /// Snapshot-Bit loeschen, Target auf das (wiederhergestellte) Minimum als neutrale Basis der Vanilla-Formel.
        /// Vorher DREIMAL ausgeschrieben: DynPhaseRestorePhases (Deaktivierung), die V443.15-V-6-Heilung in
        /// DynPhaseTakeoverPhases (Lock+Snapshot aus einem Downgrade-Roundtrip) und der Lock-Zweig des
        /// Phasen-Lock-Toggles in UISystem.UIBindings. Was der Aufrufer ZUSAETZLICH tut (Learned-Capture,
        /// Delta-Nullung), bleibt beim Aufrufer. Burst-vertraeglich.
        /// </summary>
        public static void DynPhaseRestorePhaseUserValues(ref CustomPhaseData phase)
        {
            phase.m_MinimumDuration = phase.m_SavedMinimumDuration;
            phase.m_MaximumDuration = phase.m_SavedMaximumDuration;
            phase.m_TargetDurationMultiplier = phase.m_SavedTargetDurationMultiplier;
            phase.m_TargetDuration = phase.m_MinimumDuration;
            phase.m_Options &= ~CustomPhaseData.Options.HasDynPhaseSnapshot;
        }

        /// <summary>
        /// V446.0: Rundendiagnose einer Phase nullen (m_LastCalcDelta / m_LastFlowRate / m_LastAvgDemand /
        /// m_LastQueueShare). Drei Schreiber teilen die Liste (Takeover, Unlock mit vorhandenem Snapshot,
        /// DynPhaseRestartLearning) — wer ein Diagnosefeld ergaenzt, ergaenzt es HIER.
        /// </summary>
        public static void DynPhaseClearRoundDiagnostics(ref CustomPhaseData phase)
        {
            phase.m_LastCalcDelta = 0f;
            phase.m_LastFlowRate = 0f;
            phase.m_LastAvgDemand = 0f;
            phase.m_LastQueueShare = 0f; // V443.0 DIAG
        }

        /// <summary>
        /// V446.0 (Audit K1): Fenster-Akkumulatoren einer Phase nullen (m_DemandAccum / m_PedDemandAccum /
        /// m_FlowAccum / m_GreenTicks / m_QueueDemandAccum) — der naechste Messfenster-Start. Vier Stellen in
        /// CalculateDynamicPhaseDurations (Dirty-Guard, All-Locked-Runde, Pass B locked, Pass B flex) schrieben
        /// dieselben fuenf Zuweisungen; ein neuer Akkumulator (V443.0 brachte m_QueueDemandAccum) musste an
        /// allen vier nachgezogen werden. Burst-vertraeglich.
        /// </summary>
        public static void DynPhaseResetWindowAccumulators(ref CustomPhaseData phase)
        {
            phase.m_DemandAccum = 0f;
            phase.m_PedDemandAccum = 0f;
            phase.m_FlowAccum = 0f;
            phase.m_GreenTicks = 0;
            phase.m_QueueDemandAccum = 0f; // V443.0 DIAG
        }

        /// <summary>
        /// V442.90 AUTOMATIC TAKEOVER: for every phase WITHOUT a snapshot, save the
        /// user's Min/Max/Multiplier into m_Saved*, set the HasDynPhaseSnapshot bit and
        /// neutralize the live values to the automation band (Min 8 / Max 90 / Mult 1,
        /// target 20s base). Phases that already carry a snapshot are untouched.
        /// Called from the UI setter + topology notify (synchronous, pause-safe) AND
        /// from the dirty guard (sim-side fallback: covers pre-takeover saves loaded
        /// with the mode active). Burst-compatible (pure struct ops).
        /// </summary>
        public static void DynPhaseTakeoverPhases(DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                // V443.15: Locked phases keep user values — skip takeover entirely.
                if ((phase.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0)
                {
                    // V443.15 V-6 HEALING: Downgrade-roundtrip can leave Lock+Snapshot
                    // (old build's takeover snapshotted the locked phase because it didn't
                    // know the Lock bit). Heal by restoring from the snapshot — the Saved*
                    // values are the user's originals, which is exactly what a locked phase
                    // should hold. Makes the invariant "Lock and Snapshot are mutually
                    // exclusive" self-healing across version boundaries.
                    if ((phase.m_Options & CustomPhaseData.Options.HasDynPhaseSnapshot) != 0)
                    {
                        DynPhaseRestorePhaseUserValues(ref phase); // V446.0: Formel-Quelle (Saved* zurueck, Target = Min, Bit weg)
                        customPhaseDataBuffer[i] = phase;
                    }
                    continue;
                }
                if ((phase.m_Options & CustomPhaseData.Options.HasDynPhaseSnapshot) == 0)
                {
                    // V446.0: Formel-Quelle DynPhaseTakeoverPhase (Snapshot + Automatik-Band + V442.96-Diagnose-Nullung).
                    DynPhaseTakeoverPhase(ref phase);
                    customPhaseDataBuffer[i] = phase;
                }
            }
        }

        /// <summary>
        /// V442.90: Restore the user's pre-takeover values on deactivation and clear the
        /// snapshot bit; targets reset to the (restored) minimum so the vanilla formula
        /// takes over from a neutral baseline (subsumes the V442.74 NeedsReset loop).
        /// Called from the UI setter (synchronous, pause-safe) AND from the mode==0
        /// fallback path below AND from the GW hard-exclusivity healing.
        /// V442.96: BEFORE overwriting, the learned m_TargetDuration of every
        /// snapshot-carrying phase is captured into m_LearnedTargetDuration and the CTL
        /// fingerprint is stamped — a later re-activation resumes the calibration via
        /// DynPhaseTryResumeLearned instead of restarting at 20s (Zessons [2]/[7]).
        /// V443.4: capture only happens when the calibration finished (round >= 3) —
        /// see the capture-gate comment in the body.
        /// </summary>
        public static void DynPhaseRestorePhases(ref CustomTrafficLights customTrafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            // V443.4 CAPTURE GATE (Zessons-Testrunde, log-proven): only a session whose
            // calibration finished (round >= 3) carries real learned targets. Before
            // this gate a quick activate->deactivate toggle at round 0 (a) stamped a
            // fingerprint over NEUTRAL 20s targets ("learned captured (fingerprint=8)"
            // with every tgt=20,0 in the log) so the next activation resumed with
            // nothing and SKIPPED the calibration, and (b) OVERWROTE a good older
            // m_LearnedTargetDuration from a previous session with those 20s values.
            // With the gate an unfinished session touches neither: an older valid
            // learned state survives the toggle, a never-learned one never fakes one.
            bool captureLearned = customTrafficLights.m_DynPhaseRound >= 3;
            bool anySnapshot = false;
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                if ((phase.m_Options & CustomPhaseData.Options.HasDynPhaseSnapshot) != 0)
                {
                    anySnapshot = true;
                    if (captureLearned)
                        phase.m_LearnedTargetDuration = phase.m_TargetDuration; // V442.96 — VOR dem Restore (ueberschreibt Target)
                    DynPhaseRestorePhaseUserValues(ref phase); // V446.0: Formel-Quelle (setzt auch Target = Min)
                }
                phase.m_TargetDuration = phase.m_MinimumDuration; // auch snapshot-freie Phasen: neutrale Basis der Vanilla-Formel
                customPhaseDataBuffer[i] = phase;
            }
            // V442.96: Fingerprint only when real learned targets were captured (an
            // empty buffer or a snapshot-free legacy state must not fake a resume).
            // Buffer length > 255 is impossible (16-phase limit), cast is safe.
            // V443.4: additionally gated on the finished calibration (see above) —
            // an existing older fingerprint deliberately stays untouched then.
            if (anySnapshot && captureLearned)
                customTrafficLights.m_DynPhaseLearnedPhaseCount = (byte)customPhaseDataBuffer.Length;
        }

        /// <summary>
        /// V442.96: Resume the learned targets on RE-activation (Zessons [2]/[7] — the
        /// off/on toggle previously threw the whole calibration away: round=0, targets
        /// back to 20s, three fresh calibration rounds). Preconditions: the takeover has
        /// already neutralized the phases, and the CTL fingerprint matches the current
        /// phase count (structural edits invalidate it via NotifyPhaseTopologyChanged).
        /// The learned targets are mode-independent — the mode only sets reaction tempo
        /// (window size + EMA alpha), the targets describe the INTERSECTION — so a
        /// resume applies across mode choices. Sets round to 4 (past the calibration
        /// boost: the next windows adjust with the mode alpha from the learned state,
        /// and the round&lt;=1 jump path cannot wipe the learned values).
        /// Returns true when the resume was applied.
        /// </summary>
        public static bool DynPhaseTryResumeLearned(ref CustomTrafficLights customTrafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            int phaseCount = customPhaseDataBuffer.Length;
            if (phaseCount == 0 || customTrafficLights.m_DynPhaseLearnedPhaseCount != (byte)phaseCount)
                return false;
            // All-or-nothing: every FLEXIBLE phase needs a plausible learned value, otherwise the
            // mixed state (some 20s, some learned) would distort the first distribution.
            // V443.15: Locked phases are skipped — they were never in the distribution and
            // have no learned target (m_LearnedTargetDuration = 0). Without the skip a single
            // locked phase would block the resume for the entire intersection (V-5).
            for (int i = 0; i < phaseCount; i++)
            {
                if ((customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0)
                    continue; // V443.15: locked — no learned target expected
                float learned = customPhaseDataBuffer[i].m_LearnedTargetDuration;
                if (!(learned >= DYNPHASE_AUTO_MIN && learned <= DYNPHASE_MAX))
                    return false;
            }
            for (int i = 0; i < phaseCount; i++)
            {
                if ((customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0)
                    continue; // V443.15: locked — keep user target
                CustomPhaseData phase = customPhaseDataBuffer[i];
                phase.m_TargetDuration = phase.m_LearnedTargetDuration;
                customPhaseDataBuffer[i] = phase;
            }
            customTrafficLights.m_DynPhaseRound = 4; // calibrated — mode alpha applies from here
            return true;
        }

        /// <summary>
        /// V442.96: User-requested "start a fresh measurement" (UI reset button,
        /// Zessons [7]): wipes the learned targets + fingerprint and — while the mode
        /// is active — restarts the calibration from the neutral baseline (round 0,
        /// targets back to DYNPHASE_AUTO_TARGET, diagnostics cleared, dirty window).
        /// With the mode inactive only the learned state is wiped; the live targets
        /// belong to the vanilla formula then and stay untouched.
        /// </summary>
        public static void DynPhaseRestartLearning(ref CustomTrafficLights customTrafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                phase.m_LearnedTargetDuration = 0f;
                if (customTrafficLights.m_DynamicPhaseMode > 0
                    && (phase.m_Options & CustomPhaseData.Options.HasDynPhaseSnapshot) != 0)
                {
                    phase.m_TargetDuration = DYNPHASE_AUTO_TARGET;
                    DynPhaseClearRoundDiagnostics(ref phase); // V446.0: Formel-Quelle
                }
                customPhaseDataBuffer[i] = phase;
            }
            customTrafficLights.m_DynPhaseLearnedPhaseCount = 0;
            customTrafficLights.m_DynPhaseRound = 0;
            customTrafficLights.m_DynPhaseChipLog.Clear(); // V443.1 [2]: fresh measurement = fresh history
            customTrafficLights.ResetDynPhaseWindow();
        }

        public static void CalculateDynamicPhaseDurations(ref CustomTrafficLights customTrafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            byte mode = customTrafficLights.m_DynamicPhaseMode;
            int phaseCount = customPhaseDataBuffer.Length;

            // V442.74: Clean deactivation — reset all m_TargetDuration so the vanilla formula
            // takes over from a neutral baseline instead of inheriting inflated DynPhase values.
            // V442.90: the restore helper additionally puts the user's pre-takeover
            // Min/Max/Mult back. FALLBACK path only — the UI setter already restores
            // synchronously on deactivation (pause-safe); this catches any other route
            // to mode 0.
            if (mode == 0)
            {
                if (customTrafficLights.m_DynPhaseNeedsReset && phaseCount > 0)
                {
                    DynPhaseRestorePhases(ref customTrafficLights, customPhaseDataBuffer);
                    customTrafficLights.m_DynPhaseNeedsReset = false;
                }
                return;
            }

            // GreenWave mutual exclusion — V442.92 HARD EXCLUSIVITY (Zessons-Entscheid
            // "keine Kreuzung darf gleichzeitig GW betrieben und selbstjustierend sein"):
            // both UI gates reject creating this combination (CallSetDynamicPhaseMode
            // blocks activation while in a group, CallUpdateSyncSettings blocks joining
            // a group while the mode is active). A hybrid can therefore only come from
            // a pre-V442.92 save (or a paused-game edit window) — dissolve it here:
            // deactivate + restore the user's snapshot, so the green wave runs on the
            // user's Min/Max instead of the automation band (8/90 distorted the group
            // base cycle, see SyncGroupSystem.UpdateGroupBaseCycle via GwPhaseTicks).
            // V446.0: mode > 0 ist hier IMMER wahr (der mode == 0-Zweig oben hat returned) — das innere "if (mode > 0)"
            // war ein totes Gate; Bedingung ueber die Formel-Quelle IsGreenWaveMember (12 Spiegel, s. CTL).
            if (customTrafficLights.IsGreenWaveMember())
            {
                customTrafficLights.SetDynamicPhaseMode(0);
                DynPhaseRestorePhases(ref customTrafficLights, customPhaseDataBuffer); // no-op on an empty buffer
                customTrafficLights.m_DynPhaseNeedsReset = false; // restore done synchronously
                return;
            }

            if (phaseCount == 0) return;

            // =====================================================================
            // V442.85 DIRTY guard — activation, save/load or structural phase edit
            // marked the window stale. Zero the accumulators + counters and start a
            // clean cycle-based window. Single path for all cold-start cases.
            // (V443.4: a pure mode change no longer dirties the window — the running
            // integral survives, only the reaction tempo changes.)
            // =====================================================================
            if (customTrafficLights.m_DynPhaseWindowDirty)
            {
                // V442.90 AUTOMATIC TAKEOVER: any phase still without a snapshot gets
                // one now — sim-side fallback covering pre-takeover test saves loaded
                // with the mode active (the UI setter/topology paths already run this
                // synchronously). No-op for phases that carry the snapshot bit.
                DynPhaseTakeoverPhases(customPhaseDataBuffer);
                for (int i = 0; i < phaseCount; i++)
                {
                    CustomPhaseData phase = customPhaseDataBuffer[i];
                    DynPhaseResetWindowAccumulators(ref phase); // V446.0: Formel-Quelle (4 Stellen)
                    // V443.15 V-1: Locked phases keep their user-Max (can be >90) — the
                    // transitional clamp would cap them to the automation band [8, 90],
                    // destroying their user-set Target (e.g. user-Max=300 capped to 90).
                    // Akku-nulling STILL runs for locked (AccumulateDynPhaseDemand runs).
                    if ((phase.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) == 0)
                    {
                        // V442.87 TRANSITIONAL CLAMP (Selbst-Review-Fund): between activation
                        // and the FIRST calculation the consume path reads m_TargetDuration
                        // PURE — a stale vanilla-formula value (10 x flow x mult) could
                        // exceed 90s. Since V442.90 the bounds are the automation band
                        // (takeover neutralized Min/Max above), so this clamps stale
                        // targets into [8, 90]. PED_FLOOR needs window accumulators and is
                        // intentionally left to the first calculation.
                        float effMaxT = math.max(math.min(DYNPHASE_MAX, (float)phase.m_MaximumDuration), (float)phase.m_MinimumDuration);
                        phase.m_TargetDuration = math.clamp(phase.m_TargetDuration, (float)phase.m_MinimumDuration, effMaxT);
                    }
                    customPhaseDataBuffer[i] = phase;
                }
                customTrafficLights.m_DynPhaseTicksSinceCalc = 0;
                customTrafficLights.m_DynPhaseWindowChanges = 0;
                customTrafficLights.m_DynPhaseWindowDirty = false;
                customTrafficLights.m_DynPhaseAllClamped = false; // V442.89: unknown until the first calculation
                return;
            }

            // =====================================================================
            // V442.85 CYCLE-WINDOW trigger — recalculate once every phase had its turn
            // often enough: phaseCount x cyclesPerWindow phase STARTS were observed
            // (counted in UpdateTrafficLightState's Beginning branch). Two tick-based
            // safety rails (1 TL tick = 64/60 s real, V442.81 Einheiten-Beweis):
            //   MIN_WINDOW: never calculate on a mini window (e.g. manual phase
            //     clicking produced many starts in seconds — integrals meaningless).
            //   MAX_WINDOW: anti-hang fallback — an intersection stuck in one phase
            //     (ManualSignalGroup, no traffic on huge MinDurations) still gets a
            //     calculation on whatever the window holds; the integrals are
            //     normalized (per-tick averages), a cut window stays correct.
            // =====================================================================
            const ushort MIN_WINDOW = 25;   // ≈ 27 s real (Speed 1)
            const ushort MAX_WINDOW = 1800; // ≈ 32 min real — fallback only, normal
                                            // cycle windows stay far below this.
            int cyclesPerWindow = DynPhaseCyclesPerWindow(mode, customTrafficLights.m_DynPhaseRound);
            int changesNeeded = phaseCount * cyclesPerWindow;
            bool windowFull = customTrafficLights.m_DynPhaseWindowChanges >= changesNeeded
                && customTrafficLights.m_DynPhaseTicksSinceCalc >= MIN_WINDOW;
            bool overdue = customTrafficLights.m_DynPhaseTicksSinceCalc >= MAX_WINDOW;
            if (!windowFull && !overdue)
            {
                return;
            }

            // Real window size in ticks — counted by AccumulateDynPhaseDemand, NOT derived
            // from a constant (activation/load could desync the two).
            float windowTicks = customTrafficLights.m_DynPhaseTicksSinceCalc;

            // V442.74: Increment progress counter (capped at 255)
            if (customTrafficLights.m_DynPhaseRound < 255)
                customTrafficLights.m_DynPhaseRound++;

            // EMA alpha — how fast the dynamic duration converges.
            // V442.85: During calibration the boost alpha (0.5) applies; afterwards
            // the mode alpha takes over. V443.7: calibration duration is now mode-
            // dependent (DynPhaseCalibrationRounds) — the alpha-boost gate uses the
            // SAME formula source as DynPhaseCyclesPerWindow. The <= (not <)
            // compensates the pre-increment (round++ runs BEFORE this gate): boost
            // applies for exactly the calibRounds 1-cycle windows, then the mode
            // alpha takes over with the first mode-sized window.
            // V443.1 [4]: Grob 0.25->0.40, Standard 0.35->0.45 — the old values damped
            // TWICE (long window already averages harder; see header comment). The mode
            // separation lives in the window length, not in a second damping stage.
            float alpha;
            if (customTrafficLights.m_DynPhaseRound <= DynPhaseCalibrationRounds(mode))
            {
                alpha = 0.5f; // calibration boost — visible progress right after activation
            }
            else
            {
                alpha = mode switch
                {
                    1 => 0.40f,   // Grob: ruhig (seltene, dafuer entschiedene Uebernahme — V443.1)
                    2 => 0.45f,   // Standard: balanced (V443.1)
                    3 => 0.50f,   // Praezise: reaktiv (identisch zum Boost)
                    _ => 0.45f,
                };
            }

            // =====================================================================
            // STEP 1: Traffic load per phase from the WINDOW INTEGRALS (V442.76)
            // =====================================================================
            // load_i = flowRate + avgDemand, computed by DynPhaseLoad():
            //   flowRate  = m_FlowAccum / m_GreenTicks   — dimensionsloser Durchfahrts-Anteil
            //               pro Gruen-Tick. Vanilla LaneFlow.m_Distance ist NICHT in Metern —
            //               CarNavigationSystem.cs:2171/2183 teilt durch die Spurlaenge, Ergebnis
            //               ist ein Fortschritts-Anteil [0,1]. Pro gesaettigter Spur: ~0.07/Tick.
            //               flowRate ist damit ein NEBENSIGNAL (1-6 % des totalLoad); die
            //               eigentliche Steuerung kommt aus avgDemand.
            //   avgDemand = m_DemandAccum / windowTicks  — mean weighted queue occupancy
            //               (INCL. car lanes, the V442.75 blind spot) over the whole window.
            //               Das ist das DOMINANTE Signal (~94-99 % des totalLoad bei Verkehr).
            // V443.45 (DynPhase-Audit B-1): Die alte Behauptung „flowRate ~4 fuer eine 40s-Phase"
            // war ein Zirkelschluss — real ist flowRate ~0.03-0.15; die Kalibrierung funktioniert
            // weil avgDemand (0-6 typical) die Phase-Verteilung dominiert. DynPhase verteilt
            // de facto nach ANDRANG (Petitionen bei Rot+Gruen + Queue-Term), nicht nach Durchsatz.

            const float LOAD_FLOOR = 0.1f;           // minimum load per phase (prevents zero division)
            const float PED_FLOOR = 12f;              // V442.75: minimum seconds for phases with ped demand
            const float PED_FLOOR_THRESHOLD = 0.1f;  // V442.76: avg ped-lane occupancy that activates PED_FLOOR
            // DYNPHASE_MAX / DYNPHASE_AUTO_MIN are class-level (V442.90) — shared with the takeover helpers.
            // V443.15 I-2: Budget staerker lastabhaengig — leere Kreuzungen kuerzer (10/Phase
            // statt 15), Lastreaktion staerker (SCALE 4 statt 3), mehr Headroom (CAP 20 statt 15).
            // Nachgerechnete Werte (4 Phasen): leer 42s statt 60s (-30%), voll 120s = identisch.
            // PED_FLOOR-Folge: budget(leer) < 4*PED_FLOOR → AllClamped bei Ped-lastigen leeren
            // Kreuzungen — funktional korrekt (12s/Phase ist der Floor-Zweck), Hint-Text
            // im Frontend differenziert (V443.15 AllClamped-Hint).
            const float BASE_PER_PHASE = 10f;         // V443.15 I-2: 15→10 (leere Kreuzungen kuerzer)
            const float LOAD_SCALE = 4.0f;            // V443.15 I-2: 3→4 (staerkere Lastreaktion)
            const float LOAD_CAP_PER_PHASE = 20f;     // V443.15 I-2: 15→20 (mehr Headroom)

            // V443.15 I-1: totalLoad drives budget AND distribution — but ONLY flexible phases
            // participate. Locked phases (ExcludeFromDynPhase) keep their user-set target and
            // are excluded from the proportional distribution entirely.
            float totalLoad = 0f;
            int flexCount = 0;
            for (int i = 0; i < phaseCount; i++)
            {
                if ((customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0)
                    continue; // V443.15: locked — not in distribution
                flexCount++;
                totalLoad += DynPhaseLoad(customPhaseDataBuffer[i], windowTicks, LOAD_FLOOR);
            }

            // V443.15: All phases locked — nothing to distribute. Akkus reset, quiet chip,
            // counters reset (otherwise windowFull fires every tick from stale counts).
            if (flexCount == 0)
            {
                customTrafficLights.m_DynPhaseAllClamped = true;
                for (int i = 0; i < phaseCount; i++)
                {
                    CustomPhaseData lockedPhase = customPhaseDataBuffer[i];
                    lockedPhase.m_LastCalcDelta = 0f;
                    lockedPhase.m_LastFlowRate = lockedPhase.m_GreenTicks > 0 ? lockedPhase.m_FlowAccum / lockedPhase.m_GreenTicks : 0f;
                    lockedPhase.m_LastAvgDemand = lockedPhase.m_DemandAccum / windowTicks;
                    lockedPhase.m_LastQueueShare = lockedPhase.m_QueueDemandAccum / windowTicks;
                    DynPhaseResetWindowAccumulators(ref lockedPhase); // V446.0: Formel-Quelle
                    customPhaseDataBuffer[i] = lockedPhase;
                }
                // V443.15 F-1 FIX (Fable-Final-Audit): round was already incremented
                // ABOVE (the "Increment progress counter" block right after windowTicks, before
                // STEP 1 — V446.0: method-relative reference instead of the stale "Z. ~395") —
                // a second increment here double-counted All-Locked windows, skewing
                // calibration gates and chip numbering.
                // Quiet-round chip — uses the round already incremented above.
                uint allLockedRoundBits = (uint)customTrafficLights.m_DynPhaseRound << 16;
                while (customTrafficLights.m_DynPhaseChipLog.Length + 1 > customTrafficLights.m_DynPhaseChipLog.Capacity)
                    customTrafficLights.m_DynPhaseChipLog.RemoveAt(0);
                customTrafficLights.m_DynPhaseChipLog.Add(allLockedRoundBits | (0xFFu << 8));
                customTrafficLights.m_DynPhaseTicksSinceCalc = 0;
                customTrafficLights.m_DynPhaseWindowChanges = 0;
                return;
            }

            // =====================================================================
            // STEP 2: Calculate cycle budget EXTERNALLY (NOT from current m_TargetDuration!)
            // =====================================================================
            // V442.74 KERN-FIX: Budget aus Phasenanzahl + Verkehrslast, unabhaengig von Ist-Werten.
            // V443.15 I-1: Budget only for FLEXIBLE phases (locked keep their user targets).
            // totalLoad >= flexCount x LOAD_FLOOR > 0 — division safe (flexCount > 0 guarded above).

            float baseCycle = flexCount * BASE_PER_PHASE;
            float loadBonus = math.clamp(totalLoad * LOAD_SCALE, 0f, flexCount * LOAD_CAP_PER_PHASE);
            float budget = math.clamp(baseCycle + loadBonus, flexCount * DYNPHASE_AUTO_MIN, flexCount * DYNPHASE_MAX);

            // =====================================================================
            // STEP 3: Proportional distribution (2-pass) + EMA smoothing (V442.76)
            // =====================================================================
            // Pass A classifies each phase against its clamp band [effMin, effMax] and
            // aggregates how many seconds the clamped phases consume. Pass B distributes
            // the REMAINING budget proportionally over the unclamped phases — without
            // this, budget claimed by clamped phases simply evaporated (V442.75) and the
            // free phases were systematically starved. Loads are recomputed per pass
            // (deterministic, cheap, no allocation — Burst-friendly).
            //
            // effMax honors the user's m_MaximumDuration (V442.76 fix for befund (d)):
            // targets above user-max were never lived (timer aborts at max) and pinned
            // the UI display at the max value ("dead" phases in Zessons' test round).

            // ---- Pass A: aggregate clamp consumption (pure load shares, V442.90) ----
            // V443.15 I-1: Locked phases SKIPPED — they are not in the distribution.
            float clampedSeconds = 0f;
            float freeLoad = 0f;
            for (int i = 0; i < phaseCount; i++)
            {
                if ((customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0)
                    continue; // V443.15: locked — not in distribution
                CustomPhaseData phase = customPhaseDataBuffer[i];
                float phaseLoadA = DynPhaseLoad(phase, windowTicks, LOAD_FLOOR);
                DynPhaseClampBand(phase, windowTicks, PED_FLOOR, PED_FLOOR_THRESHOLD, DYNPHASE_MAX,
                    out float effMin, out float effMax);
                float raw = budget * (phaseLoadA / totalLoad);
                if (raw < effMin) clampedSeconds += effMin;
                else if (raw > effMax) clampedSeconds += effMax;
                else freeLoad += phaseLoadA;
            }
            float restBudget = math.max(budget - clampedSeconds, 0f);

            // V442.89: "No room" diagnostic for the status card (Zessons-Wunsch) —
            // freeLoad == 0 after Pass A means EVERY FLEXIBLE phase was clamped to its band.
            customTrafficLights.m_DynPhaseAllClamped = freeLoad <= 0f;

            // ---- Pass B: final targets + EMA ----
            for (int i = 0; i < phaseCount; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];

                // V443.15 I-1: Locked phases — skip target/EMA computation, but KEEP
                // accumulator reset + diagnostic fields (V-2/V-3). Without akku-reset,
                // accumulators grow unboundedly across windows; without delta=0, the
                // chip-log shows ghost chips from the last pre-lock round forever.
                if ((phase.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0)
                {
                    phase.m_LastCalcDelta = 0f; // V-3: no ghost chips
                    // Diagnostics: compute from accumulators for UI display (Rate/Demand)
                    phase.m_LastFlowRate = phase.m_GreenTicks > 0 ? phase.m_FlowAccum / phase.m_GreenTicks : 0f;
                    phase.m_LastAvgDemand = phase.m_DemandAccum / windowTicks;
                    phase.m_LastQueueShare = phase.m_QueueDemandAccum / windowTicks;
                    // Akku-reset (V-2: prevent unbounded growth)
                    DynPhaseResetWindowAccumulators(ref phase); // V446.0: Formel-Quelle
                    customPhaseDataBuffer[i] = phase;
                    continue;
                }

                float phaseLoad = DynPhaseLoad(phase, windowTicks, LOAD_FLOOR,
                    out float diagFlowRate, out float diagAvgDemand); // V442.77: diagnostics
                DynPhaseClampBand(phase, windowTicks, PED_FLOOR, PED_FLOOR_THRESHOLD, DYNPHASE_MAX,
                    out float effMin, out float effMax);
                float raw = budget * (phaseLoad / totalLoad);

                float newDuration;
                if (raw < effMin) newDuration = effMin;
                else if (raw > effMax) newDuration = effMax;
                else if (freeLoad > 0f)
                {
                    // Unclamped: share of the remaining budget (can clamp again — that
                    // residue is accepted; a fixed 2-pass scheme stays deterministic).
                    newDuration = math.clamp(restBudget * (phaseLoad / freeLoad), effMin, effMax);
                }
                else newDuration = effMin; // all phases clamped — nothing left to distribute

                // EMA: smooth transition from current to new
                float currentDuration = phase.m_TargetDuration;
                float smoothed;
                if (currentDuration < phase.m_MinimumDuration || customTrafficLights.m_DynPhaseRound <= 1)
                {
                    // First run or uninitialized: jump directly to calculated value
                    smoothed = newDuration;
                }
                else
                {
                    smoothed = alpha * newDuration + (1f - alpha) * currentDuration;
                }

                // Final clamp — belt-and-suspenders with user Min/Max. PED_FLOOR only acts
                // inside newDuration (the EMA converges towards it); since V442.76 the floor
                // decision is accumulator-based (mean over the window), so it no longer
                // flickers with the active-phase snapshot as in V442.75.
                smoothed = math.clamp(smoothed, (float)phase.m_MinimumDuration, effMax);

                // V442.76: Track the applied delta for the UI activity display
                // ("Letzte Anpassung: P1 +4s ...") — consumed by UISystem bindings.
                phase.m_LastCalcDelta = smoothed - currentDuration;

                // V442.77: Persist the load components of this window for calibration
                // diagnostics (UI "Fluss"/"Andrang" stats + debug log) — set BEFORE the
                // accumulator reset below wipes their sources.
                phase.m_LastFlowRate = diagFlowRate;
                phase.m_LastAvgDemand = diagAvgDemand;
                // V443.0 DIAG: queue share of avgDemand — same windowTicks normalization
                // as DynPhaseLoad's avgDemand, so "(q=…)" is directly comparable to "dem=".
                phase.m_LastQueueShare = phase.m_QueueDemandAccum / windowTicks;

                // V442.85: m_TargetDuration is the FINAL lived value — consumed pure by
                // UpdateTrafficLightState and displayed pure by the frontend. No factor
                // may touch it downstream (a consume-side multiplier bypassed the 90s
                // cap — Zessons-Befund Testrunde V442.84). V442.90: the multiplier is
                // neutralized to 1.0 while the mode is active (takeover), so it no
                // longer participates in the calculation at all.
                phase.m_TargetDuration = smoothed;

                // V442.76: Reset window accumulators — next window starts fresh
                DynPhaseResetWindowAccumulators(ref phase); // V446.0: Formel-Quelle

                customPhaseDataBuffer[i] = phase;
            }

            // =====================================================================
            // V443.1 [2]: Chip history — record THIS round in the CTL-side log (see
            // m_DynPhaseChipLog field comment: the frontend-state history was lossy
            // by construction). Top-3 phases by |applied delta|, chip criterion =
            // ROUNDED delta != 0 (identical to the display rounding — one formula
            // source, no "+0s" chips). A round where nothing reached 1s writes ONE
            // quiet-round marker (idx 0xFF): Grob/Standard rounds stay visible even
            // when the intersection has converged. Entries are appended in REVERSE
            // priority order so the frontend's newest-first reversal shows the
            // largest delta first within the round. Burst-safe (FixedList, no alloc).
            // =====================================================================
            {
                int top0 = -1, top1 = -1, top2 = -1;
                float abs0 = 0f, abs1 = 0f, abs2 = 0f;
                for (int i = 0; i < phaseCount; i++)
                {
                    float d = customPhaseDataBuffer[i].m_LastCalcDelta;
                    if ((int)math.round(d) == 0) continue;
                    float a = math.abs(d);
                    if (a > abs0) { top2 = top1; abs2 = abs1; top1 = top0; abs1 = abs0; top0 = i; abs0 = a; }
                    else if (a > abs1) { top2 = top1; abs2 = abs1; top1 = i; abs1 = a; }
                    else if (a > abs2) { top2 = i; abs2 = a; }
                }
                int chipCount = top0 < 0 ? 1 : (top2 >= 0 ? 3 : (top1 >= 0 ? 2 : 1));
                while (customTrafficLights.m_DynPhaseChipLog.Length + chipCount > customTrafficLights.m_DynPhaseChipLog.Capacity)
                {
                    customTrafficLights.m_DynPhaseChipLog.RemoveAt(0); // FIFO — oldest chip out
                }
                uint roundBits = (uint)customTrafficLights.m_DynPhaseRound << 16;
                if (top0 < 0)
                {
                    customTrafficLights.m_DynPhaseChipLog.Add(roundBits | (0xFFu << 8)); // quiet round
                }
                else
                {
                    if (top2 >= 0) customTrafficLights.m_DynPhaseChipLog.Add(roundBits | ((uint)top2 << 8) | DynPhaseChipDeltaByte(customPhaseDataBuffer[top2].m_LastCalcDelta));
                    if (top1 >= 0) customTrafficLights.m_DynPhaseChipLog.Add(roundBits | ((uint)top1 << 8) | DynPhaseChipDeltaByte(customPhaseDataBuffer[top1].m_LastCalcDelta));
                    customTrafficLights.m_DynPhaseChipLog.Add(roundBits | ((uint)top0 << 8) | DynPhaseChipDeltaByte(customPhaseDataBuffer[top0].m_LastCalcDelta));
                }
            }

            customTrafficLights.m_DynPhaseTicksSinceCalc = 0;
            customTrafficLights.m_DynPhaseWindowChanges = 0; // V442.85: next cycle window
        }

        /// <summary>
        /// V443.1 [2]: Low byte of one chip-log entry — the applied delta in whole
        /// seconds as a two's-complement sbyte (clamped ±99; the automation band is
        /// ±90 max, so the clamp never truncates a real value). Formula source for the
        /// chip writer above; decoded by UISystem's GetMainPanel ((sbyte)(entry &amp; 0xFF)).
        /// </summary>
        private static uint DynPhaseChipDeltaByte(float delta)
        {
            return (uint)(byte)(sbyte)math.clamp((int)math.round(delta), -99, 99);
        }

        /// <summary>
        /// V442.85: Cycles per measurement window — formula source for the calculation
        /// trigger above AND the UI window-progress binding (UISystem.UIBindings
        /// GetMainPanel syncSettings) — keep both consumers on this method.
        /// During calibration (round &lt; DynPhaseCalibrationRounds) the window is always
        /// 1 cycle — the boost gives visible progress right after activation.
        /// V443.7 (Zessons-Testrunde "bleibt bei Kalibrierung 1/3 bei jedem Modus"):
        /// calibration rounds are now MODE-DEPENDENT — Praezise's normal operation IS
        /// 1-cycle/alpha=0.5, so a 3-round calibration was 100% redundant there; Grob
        /// needs 3 rounds because its 4-cycle window would delay the first result.
        /// </summary>
        public static int DynPhaseCyclesPerWindow(byte mode, byte round)
        {
            if (round < DynPhaseCalibrationRounds(mode)) return 1;
            return mode switch
            {
                1 => 4, // Grob
                2 => 3, // Standard
                3 => 1, // Praezise
                _ => 3,
            };
        }

        /// <summary>
        /// V443.7: Mode-dependent calibration duration — formula source for
        /// DynPhaseCyclesPerWindow (window size during calibration), the alpha-boost
        /// gate in CalculateDynamicPhaseDurations, AND the frontend calibration
        /// indicator. Keep ALL THREE consumers on this method.
        /// Praezise = 1 round (normal operation is already 1-cycle/alpha=0.5).
        /// Standard = 2 rounds (moderate ramp-up).
        /// Grob = 3 rounds (4-cycle windows would delay the first visible result).
        /// </summary>
        public static int DynPhaseCalibrationRounds(byte mode)
        {
            return mode switch
            {
                1 => 3, // Grob: longest boost (first real window = 4 cycles)
                2 => 2, // Standard: moderate boost
                3 => 1, // Praezise: minimal boost (normal operation = same params)
                _ => 2,
            };
        }

        // V442.90: DynPhaseWeight (V442.85 distribution weight) REMOVED — the automatic
        // takeover neutralizes the multiplier to 1.0 while the mode is active and locks
        // the slider, so the weighted sum was dead code. Distribution runs on pure load.

        /// <summary>
        /// V442.76: Per-phase traffic load from the window integrals (formula source for
        /// STEP 1 totalLoad AND both distribution passes — keep all call sites identical).
        /// flowRate = dimensionsloser Durchfahrts-Anteil pro Gruen-Tick (NICHT Meter —
        /// V443.45 DynPhase-Audit B-1: CarNavigationSystem.cs:2171/2183 teilt durch die
        /// Spurlaenge, Ergebnis ist ein Fortschritts-Anteil [0,1]; TrafficFlowSystem.cs:72-74
        /// lerpt in die Zeit-Buckets). Real ~0.03-0.15 bei Verkehr → NEBENSIGNAL (1-6 % Load).
        /// avgDemand = mean weighted queue occupancy over the window — DOMINANTES Signal.
        /// </summary>
        private static float DynPhaseLoad(in CustomPhaseData phase, float windowTicks, float loadFloor)
        {
            return DynPhaseLoad(phase, windowTicks, loadFloor, out _, out _);
        }

        /// <summary>V442.77: Overload exposing the load components for diagnostics (UI stats + debug log).</summary>
        private static float DynPhaseLoad(in CustomPhaseData phase, float windowTicks, float loadFloor,
            out float flowRate, out float avgDemand)
        {
            flowRate = phase.m_GreenTicks > 0 ? phase.m_FlowAccum / phase.m_GreenTicks : 0f;
            avgDemand = phase.m_DemandAccum / windowTicks;
            return math.max(flowRate + avgDemand, loadFloor);
        }

        /// <summary>
        /// V442.76: Clamp band [effMin, effMax] for one phase. effMin includes the
        /// accumulator-based PED_FLOOR (mean ped occupancy over the window above threshold);
        /// effMax honors the user's m_MaximumDuration and never falls below effMin.
        /// </summary>
        private static void DynPhaseClampBand(in CustomPhaseData phase, float windowTicks,
            float pedFloor, float pedFloorThreshold, float dynPhaseMax,
            out float effMin, out float effMax)
        {
            effMin = (float)phase.m_MinimumDuration;
            float avgPedDemand = phase.m_PedDemandAccum / windowTicks;
            if (avgPedDemand > pedFloorThreshold)
                effMin = math.max(effMin, pedFloor);
            effMax = math.max(math.min(dynPhaseMax, (float)phase.m_MaximumDuration), effMin);
        }

        /// <summary>
        /// V442.96: Count the VEHICLES on the approach edge lanes feeding each phase
        /// (Zessons-Testrunden-Befund [4]: the m_*LaneOccupied counters count LANES with
        /// a petition — one waiting car and a 200m backlog were the same demand signal,
        /// and vehicles still rolling towards the intersection only counted once their
        /// petition arrived). Runs every TL tick while the mode is active, AFTER
        /// CalculatePriority (fresh LaneSignal reads) and BEFORE AccumulateDynPhaseDemand
        /// (which consumes m_QueueVehicles via QUEUE_WEIGHT).
        ///
        /// Mechanics: every node sub-lane knows its feeding edge lane
        /// (ExtraLaneSignal.m_SourceSubLane, maintained by CustomPhaseProcessor and
        /// recovered after load via INIT-RECOVERY-1). One source lane can feed SEVERAL
        /// node lanes (one lane serving left+straight) and several phases — vehicles are
        /// therefore credited per (source lane, phase) pair exactly ONCE, tracked by a
        /// credited-bits map. Trailers (VehicleController) are filtered like every other
        /// TTE vehicle count (V426.60 pattern). Vehicles are counted lazily per source
        /// lane on its first crediting sub-lane.
        ///
        /// Scope: car lanes only — tracks keep their own priority mechanics (trains do
        /// not queue on approach lanes the same way), pedestrians are covered by
        /// PED_FLOOR. Reach: the DIRECT approach segment only, ending hard at the
        /// previous NODE by construction (the source lane never crosses a node — edges
        /// are max 200m, NetInitializeSystem:871; composition changes create intermediate
        /// nodes that shorten the reach, V443.15 Fable-Recherche [SICHER am Decomp]).
        /// A backlog beyond the first segment already saturates this signal at long edges;
        /// at SHORT edges (composition splits, RoadBuilder transitions) the count
        /// underestimates. V443.16 CHAIN-TRACING: after the direct count, an inline chain
        /// trace follows topologically unique predecessor segments (all INCOMING car-lanes of a
        /// hinter-node feed into our approach edge → every vehicle MUST pass through our
        /// intersection). Stops at traffic lights, branches, distance budget 200m, step
        /// limit 4. Decomp-proven: edges max 200m (NetInitializeSystem:871), LaneSignal
        /// only at TrafficLights nodes (LaneSystem:3453-3457). Vehicles added to the same
        /// m_QueueVehicles field → same Cap 40 → same +8 max on the 0-6 demand scale.
        /// </summary>
        public static void CountApproachQueues(PatchedTrafficLightSystem.UpdateTrafficLightsJob job, Entity nodeEntity, in CustomTrafficLights customTrafficLights, NativeList<Entity> laneSignals, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            // V442.97 (Audit): Gates FIRST — the sole SIM consumer of m_QueueVehicles is
            // AccumulateDynPhaseDemand, itself mode- AND GW-gated. V443.16: the debug log
            // (UIBindings) also reads m_QueueVehicles+m_ChainVehicles, but is itself mode-
            // gated (GetMainPanel, DynPhase-Kalibrierungs-Log — V446.0: method reference instead of
            // the stale line number "Z.769"). Stale values after deactivation are therefore never consumed,
            // and every active tick starts with the reset loop below before counting.
            // Why the gates come BEFORE the reset (V445.4: sentence repaired, it was a dangling
            // fragment): running the reset unconditionally cost a read-modify-write pass over the
            // phase buffer EVERY tick for EVERY CustomPhase intersection without automation.
            if (customTrafficLights.m_DynamicPhaseMode == 0) return;
            if (customTrafficLights.IsGreenWaveMember()) return; // GW exclusivity guard (matches AccumulateDynPhaseDemand) — V446.0: Formel-Quelle

            // V445.6 (Opus H-2): EIN Read-Modify-Write je Phase statt zwei Schleifen ueber denselben Buffer
            // (V443.16 hatte den Chain-Reset als eigene Schleife daneben gesetzt) — Semantik identisch,
            // beide Felder gehoeren zum selben Element.
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                phase.m_QueueVehicles = 0;
                phase.m_ChainVehicles = 0; // V443.16: chain diagnostics reset alongside the direct queue reset
                customPhaseDataBuffer[i] = phase;
            }

            // V445.9 (Perf, Teil 1b): Iteration ueber die vorgefilterte Signal-Liste des Jobs (FillLaneSignals — genau die
            // Node-SubLanes MIT LaneSignal, in Buffer-Reihenfolge; der Custom-Pfad schliesst MoveableBridge aus, nur dort
            // kaeme die SubNet-Erweiterung hinzu) statt des ganzen SubLane-Buffers mit TryGet-Miss je signalfreier Lane
            // (Gehweg-Ecken, Utility-/Secondary-Lanen). Dieselbe Umstellung in CalculatePriority und CalculateFlow;
            // UpdateFlowHistory braucht weiter den ganzen Buffer (zaehlt LaneObjects auf allen Car-Lanen).
            // source lane -> phase bits already credited (dedup per source AND phase).
            var creditedBits = new NativeHashMap<Entity, ushort>(laneSignals.Length, Allocator.Temp);
            // source lane -> lazily counted vehicles (count LaneObjects only once per source).
            // V443.16: edge -> GroupMask union for chain tracing (filled in the direct-count loop).
            // V445.7 (Opus N-5): Kapazitaet 8 = typische Armzahl; Kreuzungen mit mehr Zufahrten (RoadBuilder) rehashen
            // einmal — Allocator.Temp im Job, guenstig. Die ConnectedEdge-Zahl liegt dieser Methode nicht vor.
            var edgeBits = new NativeHashMap<Entity, ushort>(8, Allocator.Temp);
            var sourceVehicles = new NativeHashMap<Entity, int>(laneSignals.Length, Allocator.Temp);
            for (int s = 0; s < laneSignals.Length; s++)
            {
                Entity subLaneEntity = laneSignals[s];
                LaneSignal laneSignal = job.m_LaneSignalData[subLaneEntity]; // V445.9: Liste = Lanes MIT Signal (kein TryGet)
                if (laneSignal.m_GroupMask == 0)
                    continue;
                if (job.m_ExtraTypeHandle.m_MasterLane.HasComponent(subLaneEntity))
                    continue;
                if (!job.m_ExtraTypeHandle.m_ExtraLaneSignal.TryGetComponent(subLaneEntity, out var extraLaneSignal))
                    continue;
                Entity source = extraLaneSignal.m_SourceSubLane;
                if (source == Entity.Null || !job.m_ExtraTypeHandle.m_CarLane.HasComponent(source))
                    continue;

                creditedBits.TryGetValue(source, out ushort credited);
                ushort newBits = (ushort)(laneSignal.m_GroupMask & ~credited);
                if (newBits == 0)
                    continue;

                if (!sourceVehicles.TryGetValue(source, out int vehicles))
                {
                    vehicles = 0;
                    if (job.m_LaneObjects.TryGetBuffer(source, out var laneObjects))
                    {
                        foreach (var lo in laneObjects)
                        {
                            // V426.60 trailer filter: entities with a Controller component are
                            // towed by another vehicle and must not be counted separately.
                            if (!job.m_ExtraTypeHandle.m_VehicleController.HasComponent(lo.m_LaneObject))
                                vehicles++;
                        }
                    }
                    sourceVehicles[source] = vehicles;
                }

                if (vehicles > 0)
                {
                    for (int i = 0; i < customPhaseDataBuffer.Length; i++)
                    {
                        if ((newBits & (1 << i)) == 0)
                            continue;
                        CustomPhaseData phase = customPhaseDataBuffer[i];
                        int sum = phase.m_QueueVehicles + vehicles;
                        phase.m_QueueVehicles = (ushort)math.min(sum, ushort.MaxValue);
                        customPhaseDataBuffer[i] = phase;
                    }
                }
                creditedBits[source] = (ushort)(credited | newBits);

                // V443.16: Collect edge→GroupMask unions for the chain trace below.
                // Owner of the source lane = the approach Edge entity.
                if (job.m_OwnerData.TryGetComponent(source, out var sourceOwner))
                {
                    Entity edgeEntity = sourceOwner.m_Owner;
                    // V446.0 (Audit K4): ein Hash-Lookup statt drei (ContainsKey + Get + Set) je Signal-Lane und Tick.
                    if (edgeBits.TryGetValue(edgeEntity, out ushort existingBits))
                        edgeBits[edgeEntity] = (ushort)(existingBits | laneSignal.m_GroupMask);
                    else
                        edgeBits.Add(edgeEntity, laneSignal.m_GroupMask);
                }
            }

            // V443.16 CHAIN-TRACING: for each unique approach edge, trace backwards through
            // topologically unique predecessor segments and count additional vehicles.
            const int MAX_CHAIN_STEPS = 4;
            const float CHAIN_DIST_BUDGET = 200f;
            // V445.9 (Perf, Teil 1b): Lane-Daten je Kettenschritt EINMAL lesen statt je Vergleichspaar. Die
            // Eindeutigkeits-Pruefung unten verglich jede Hinter-Node-Lane mit jeder curEdge-Lane und holte die
            // Lane-Komponente der curEdge-Lane bei JEDEM Paar neu (zwei Schleifen isOutgoing + feedsCurEdge =>
            // 2 x N x M Lookups je Schritt); die Zaehl-Schleife holte je Vorgaenger-Lane alle Hinter-Node-Lanes erneut
            // (P x N). Jetzt zwei Temp-Listen (einmal je Aufruf allokiert, je Schritt Clear): curEdge-Lanes und
            // Hinter-Node-Lanes mit erfolgreichem TryGet in Buffer-Reihenfolge => M + N Lookups je Schritt, die
            // Vergleiche laufen auf Kopien. Semantik bit-identisch: ein TryGet-Miss war ein "continue" des Paares
            // (= Lane fehlt in der Liste), die inneren Schleifen brechen beim ersten Treffer in derselben Reihenfolge
            // ab, die Ergebnisse sind bools. Nur bei aktiver Selbstjustierung erreicht (Gates am Methodenkopf).
            var curEdgeLaneData = new NativeList<Lane>(16, Allocator.Temp);
            var hinterLaneData = new NativeList<Lane>(32, Allocator.Temp);
            foreach (var kv in edgeBits)
            {
                Entity startEdge = kv.Key;
                ushort edgeGroupMask = kv.Value;
                if (!job.m_CurveData.TryGetComponent(startEdge, out var startCurve))
                    continue;
                // Long approach edges (>=200m) already saturate the cap — no chain needed.
                float dist = startCurve.m_Length;
                if (dist >= CHAIN_DIST_BUDGET)
                    continue;

                Entity curEdge = startEdge;
                Entity curNode = nodeEntity;
                int chainVehicles = 0;
                for (int step = 0; step < MAX_CHAIN_STEPS && dist < CHAIN_DIST_BUDGET; step++)
                {
                    // Navigate to the hinter-node (the OTHER end of curEdge from curNode)
                    if (!job.m_EdgeData.TryGetComponent(curEdge, out var edge))
                        break;
                    Entity hinterNode = (edge.m_Start == curNode) ? edge.m_End : edge.m_Start;
                    if (hinterNode == nodeEntity) break; // loop-edge guard
                    if (!job.m_SubLanes.TryGetBuffer(hinterNode, out var hinterSubLanes))
                        break;

                    // V445.9: Lane-Caches fuer diesen Schritt fuellen (Begruendung am Listen-Kopf vor der Kanten-Schleife).
                    curEdgeLaneData.Clear();
                    if (job.m_SubLanes.TryGetBuffer(curEdge, out var curEdgeLanes))
                    {
                        for (int el = 0; el < curEdgeLanes.Length; el++)
                        {
                            if (job.m_LaneData.TryGetComponent(curEdgeLanes[el].m_SubLane, out var cachedLane))
                                curEdgeLaneData.Add(cachedLane);
                        }
                    }
                    hinterLaneData.Clear();
                    for (int hl = 0; hl < hinterSubLanes.Length; hl++)
                    {
                        if (job.m_LaneData.TryGetComponent(hinterSubLanes[hl].m_SubLane, out var cachedLane))
                            hinterLaneData.Add(cachedLane);
                    }

                    // V443.16 F1-FIX (Fable-Audit): Uniqueness check — all INCOMING car
                    // node-lanes of hinterNode must feed into curEdge. OUTGOING lanes
                    // (traffic coming FROM curEdge, i.e. the opposite direction on a
                    // two-way street) are SKIPPED — their m_StartNode matches a curEdge
                    // lane, meaning they originate from curEdge and head into predEdge.
                    // Without this skip, every two-way through-node aborts the trace
                    // because the outgoing lane's m_EndNode points to predEdge, not curEdge.
                    bool allUnique = true;
                    bool anyInlet = false;
                    bool hasSignal = false;
                    // Cache curEdge sublanes ONCE (was per-node-lane before — F6 hoist); V445.9: jetzt die Lane-DATEN
                    // (curEdgeLaneData, oben) — eine leere Liste (kein SubLane-Buffer) wirkt wie das fruehere hasCurEdgeLanes=false.
                    for (int nl = 0; nl < hinterSubLanes.Length; nl++)
                    {
                        Entity nlEntity = hinterSubLanes[nl].m_SubLane;
                        if (!job.m_ExtraTypeHandle.m_CarLane.HasComponent(nlEntity)) continue;
                        if (job.m_ExtraTypeHandle.m_MasterLane.HasComponent(nlEntity)) continue;
                        if (job.m_LaneSignalData.HasComponent(nlEntity)) { hasSignal = true; break; }
                        if (!job.m_LaneData.TryGetComponent(nlEntity, out var nlLane)) continue;

                        // F1: Check if this node-lane ORIGINATES from curEdge (outgoing).
                        // If its m_StartNode matches any curEdge lane end, it's traffic
                        // that already passed through — skip it from the uniqueness check.
                        bool isOutgoing = false;
                        for (int el = 0; el < curEdgeLaneData.Length; el++)
                        {
                            Lane elLane = curEdgeLaneData[el];
                            if (nlLane.m_StartNode.Equals(elLane.m_StartNode) || nlLane.m_StartNode.Equals(elLane.m_EndNode))
                            {
                                isOutgoing = true;
                                break;
                            }
                        }
                        if (isOutgoing) continue; // F1: skip opposite-direction lanes

                        // Check if this INCOMING node-lane feeds into curEdge
                        bool feedsCurEdge = false;
                        for (int el = 0; el < curEdgeLaneData.Length; el++)
                        {
                            Lane elLane2 = curEdgeLaneData[el];
                            if (nlLane.m_EndNode.Equals(elLane2.m_StartNode) || nlLane.m_EndNode.Equals(elLane2.m_EndNode))
                            {
                                feedsCurEdge = true;
                                anyInlet = true;
                                break;
                            }
                        }
                        if (!feedsCurEdge) { allUnique = false; break; }
                    }
                    if (hasSignal || !allUnique || !anyInlet) break;

                    // Count vehicles on predecessor edges — V443.16 F2-FIX (Fable-Audit):
                    // only count lanes whose traffic flows TOWARDS hinterNode (not away).
                    // A lane's m_EndNode near the hinterNode = flowing towards; m_StartNode
                    // near hinterNode = flowing away (opposite direction on two-way road).
                    int prevEdgeCount = 0;
                    Entity nextEdge = Entity.Null;
                    if (job.m_ConnectedEdges.TryGetBuffer(hinterNode, out var hinterEdges))
                    {
                        for (int ce = 0; ce < hinterEdges.Length; ce++)
                        {
                            Entity predEdge = hinterEdges[ce].m_Edge;
                            if (predEdge == curEdge) continue;
                            if (!job.m_SubLanes.TryGetBuffer(predEdge, out var predLanes)) continue;
                            bool contributed = false;
                            for (int pl = 0; pl < predLanes.Length; pl++)
                            {
                                Entity plEntity = predLanes[pl].m_SubLane;
                                if (!job.m_ExtraTypeHandle.m_CarLane.HasComponent(plEntity)) continue;
                                if (job.m_ExtraTypeHandle.m_MasterLane.HasComponent(plEntity)) continue;
                                // F2: Direction filter — only count lanes heading TOWARDS hinterNode.
                                // Check if this edge-lane's end connects to one of the inlet node-lanes.
                                if (job.m_LaneData.TryGetComponent(plEntity, out var predLaneData))
                                {
                                    bool towardsHinter = false;
                                    for (int inl = 0; inl < hinterLaneData.Length; inl++) // V445.9: Cache statt TryGet je Paar
                                    {
                                        if (predLaneData.m_EndNode.Equals(hinterLaneData[inl].m_StartNode))
                                        {
                                            towardsHinter = true;
                                            break;
                                        }
                                    }
                                    if (!towardsHinter) continue; // away from hinterNode — skip
                                }
                                if (!job.m_LaneObjects.TryGetBuffer(plEntity, out var predObjs)) continue;
                                for (int po = 0; po < predObjs.Length; po++)
                                {
                                    if (!job.m_ExtraTypeHandle.m_VehicleController.HasComponent(predObjs[po].m_LaneObject))
                                        chainVehicles++;
                                }
                                contributed = true;
                            }
                            if (contributed) { prevEdgeCount++; nextEdge = predEdge; }
                        }
                    }
                    if (prevEdgeCount != 1) break; // Y-fork: counted but linear chain ends
                    if (!job.m_CurveData.TryGetComponent(nextEdge, out var nextCurve)) break;
                    dist += nextCurve.m_Length;
                    curNode = hinterNode;
                    curEdge = nextEdge;
                }

                // Credit chain vehicles to all phases served by this approach edge
                if (chainVehicles > 0)
                {
                    for (int i = 0; i < customPhaseDataBuffer.Length; i++)
                    {
                        if ((edgeGroupMask & (1 << i)) == 0) continue;
                        CustomPhaseData phase = customPhaseDataBuffer[i];
                        int sum = phase.m_QueueVehicles + chainVehicles;
                        phase.m_QueueVehicles = (ushort)math.min(sum, ushort.MaxValue);
                        phase.m_ChainVehicles = (ushort)math.min(phase.m_ChainVehicles + chainVehicles, ushort.MaxValue);
                        customPhaseDataBuffer[i] = phase;
                    }
                }
            }

            curEdgeLaneData.Dispose(); // V445.9
            hinterLaneData.Dispose();  // V445.9
            creditedBits.Dispose();
            sourceVehicles.Dispose();
            edgeBits.Dispose();
        }

        /// <summary>
        /// V442.76: Continuous demand accumulation — runs EVERY TL tick (after
        /// CalculatePriority + CalculateFlow, before CalculateDynamicPhaseDurations), so the
        /// distribution sees an INTEGRAL over the whole window instead of a single-tick
        /// snapshot. Weights: car approach lanes are the primary signal (1.0 — they were
        /// entirely missing in V442.75); the other weights are MODULATED by the phase's
        /// priority options since V443.1 [3] (Zessons: "die Prio-Optionen muessen auch
        /// die Phasenlaengen-Berechnung betreffen" — before, the flags only steered
        /// lanePriority, which the forced-sequential automation never consults):
        ///   track:       1.0 with PrioritiseTrack (the DEFAULT option — bitwise status
        ///                quo for every existing phase), 0.5 without ("like regular
        ///                vehicles": one tram lane no longer outweighs a queued car lane)
        ///   public-car:  +1.0 bonus with PrioritisePublicCar, +0.4 without (mild default)
        ///   pedestrian:  1.0 with PrioritisePedestrian, 0.4 without
        ///   bicycle:     0.6 with PrioritiseBicycle, 0.3 without
        /// A priority-option EDIT resets the measurement window + invalidates learned
        /// state (NotifyPhaseAssignmentChanged in CallUpdateCustomPhaseData) — one
        /// window must never integrate two weight regimes.
        /// Flow/green-ticks only accumulate for the active
        /// group in state Ongoing (Beginning/Ending/Changing traffic is not representative).
        /// V442.96: plus the approach-queue VEHICLE count (CountApproachQueues) at
        /// QUEUE_WEIGHT, capped at QUEUE_MAX_PER_PHASE vehicles per phase — the lane
        /// counters saturate once every lane holds ONE car; the queue term is what
        /// differentiates a rolling backlog from a single waiter (Zessons [4]). The cap
        /// keeps one long feeder lane from dominating the whole distribution and keeps
        /// the proven load scale (typ. 0-6 per phase) intact: max queue contribution is
        /// QUEUE_MAX_PER_PHASE x QUEUE_WEIGHT = 8.
        /// </summary>
        public static void AccumulateDynPhaseDemand(ref CustomTrafficLights customTrafficLights, TrafficLights trafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            if (customTrafficLights.m_DynamicPhaseMode == 0) return;
            // GW mutual exclusion — V442.92: a GW+mode hybrid only exists for the one
            // tick before CalculateDynamicPhaseDurations dissolves it (hard exclusivity,
            // legacy saves) or while the game is paused. This guard keeps the window
            // integrals untouched in that gap; accumulators AND the window counter
            // freeze together, so the averages (Accum / windowTicks) stay consistent.
            if (customTrafficLights.IsGreenWaveMember()) return; // V446.0: Formel-Quelle

            if (customTrafficLights.m_DynPhaseTicksSinceCalc < ushort.MaxValue)
                customTrafficLights.m_DynPhaseTicksSinceCalc++;

            // V442.96: Queue-term calibration — see the summary above. 0.2 per vehicle,
            // capped at 40 vehicles per phase (=> max +8 on the 0-6 lane-demand scale).
            const float QUEUE_WEIGHT = 0.2f;
            const int QUEUE_MAX_PER_PHASE = 40;

            int activeIndex = trafficLights.m_CurrentSignalGroup - 1;
            bool activeOngoing = trafficLights.m_State == TrafficLightState.Ongoing;
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                // V443.0 DIAG: queue term computed ONCE (single formula source) — it feeds
                // m_DemandAccum AND the separate diagnostic accumulator, so the debug log
                // can show the queue share of "dem" (QUEUE_WEIGHT calibration evidence).
                float queueTerm = (float)math.min((int)phase.m_QueueVehicles, QUEUE_MAX_PER_PHASE) * QUEUE_WEIGHT; // V442.96
                // V443.1 [3]: priority-option modulated weights (see summary above) —
                // the default option set (PrioritiseTrack only) reproduces the proven
                // V442.76 constants bit-for-bit; only a deliberate user choice shifts them.
                float trackWeight = (phase.m_Options & CustomPhaseData.Options.PrioritiseTrack) != 0 ? 1.0f : 0.5f;
                float publicCarWeight = (phase.m_Options & CustomPhaseData.Options.PrioritisePublicCar) != 0 ? 1.0f : 0.4f;
                float pedWeight = (phase.m_Options & CustomPhaseData.Options.PrioritisePedestrian) != 0 ? 1.0f : 0.4f;
                float bicycleWeight = (phase.m_Options & CustomPhaseData.Options.PrioritiseBicycle) != 0 ? 0.6f : 0.3f;
                phase.m_DemandAccum += (float)phase.m_CarLaneOccupied
                    + (float)phase.m_TrackLaneOccupied * trackWeight
                    + (float)phase.m_PublicCarLaneOccupied * publicCarWeight
                    + (float)phase.m_BicycleLaneOccupied * bicycleWeight
                    + (float)phase.m_PedestrianLaneOccupied * pedWeight
                    + queueTerm;
                phase.m_QueueDemandAccum += queueTerm; // V443.0 DIAG
                phase.m_PedDemandAccum += (float)phase.m_PedestrianLaneOccupied;
                if (activeOngoing && i == activeIndex)
                {
                    // m_CarFlow.x is THIS tick's fresh flow (CalculateFlow ran just before
                    // us: shift x->y->z, then accumulate into x for the active group only).
                    phase.m_FlowAccum += phase.m_CarFlow.x;
                    if (phase.m_GreenTicks < ushort.MaxValue)
                        phase.m_GreenTicks++;
                }
                customPhaseDataBuffer[i] = phase;
            }
        }

        /// <summary>V443.48: extraClearTicks-Parameter — zusaetzliche Ending-Ticks (Gelb+SafeStop) pro Phasenwechsel.
        /// Kommt aus ExtraData.m_ExtraClearTicks (Settings-Slider). 0 = kein Extra (Basis 2 Ticks = Vanilla, V443.49).
        /// Nutzt trafficLights.m_Timer (im Custom-Pfad ansonsten NICHT gelesen — Vollgrep V443.48 bestaetigt).
        /// V443.55: ECT wirkt jetzt AUCH bei GW-Kreuzungen (GW-bypass entfernt). Siehe Ending-Block.</summary>
        public static bool UpdateTrafficLightState(ref TrafficLights trafficLights, ref CustomTrafficLights customTrafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer, int extraClearTicks)
        {
            if (trafficLights.m_State == TrafficLightState.None || trafficLights.m_State == TrafficLightState.Extending || trafficLights.m_State == TrafficLightState.Extended)
            {
                trafficLights.m_State = TrafficLightState.Beginning;
                trafficLights.m_CurrentSignalGroup = 0;
                trafficLights.m_NextSignalGroup = GetNextSignalGroup(trafficLights.m_CurrentSignalGroup, customPhaseDataBuffer, customTrafficLights, out _);
                trafficLights.m_Timer = 0;
                customTrafficLights.m_Timer = 0;
                return true;
            }
            else if (trafficLights.m_State == TrafficLightState.Beginning)
            {
                if (trafficLights.m_NextSignalGroup <= 0)
                {
                    trafficLights.m_State = TrafficLightState.None; // roll a new group
                    return true;
                }
                trafficLights.m_State = TrafficLightState.Ongoing;
                trafficLights.m_CurrentSignalGroup = trafficLights.m_NextSignalGroup;
                // V443.50 DIAG entfernt: Mod.LogDebug im Job-Pfad bricht Burst-AOT (BC1002).
                // GW-Phase-Diagnose stattdessen in SGS.UpdateSync (Main-Thread, s. shouldLogDetailed).
                trafficLights.m_NextSignalGroup = 0;
                trafficLights.m_Timer = 0;
                customTrafficLights.m_Timer = 0;
                // V442.85: Cycle-based DynPhase window — count every phase START.
                // phaseCount starts ≈ one full cycle regardless of skips/order; the
                // calculation triggers once cyclesPerWindow x phaseCount starts were
                // observed (CalculateDynamicPhaseDurations). The GW check matches
                // AccumulateDynPhaseDemand's guard (V442.92: covers the one-tick gap
                // before the hard-exclusivity healing dissolves a legacy GW+mode hybrid).
                if (customTrafficLights.m_DynamicPhaseMode > 0
                    && !customTrafficLights.IsGreenWaveMember() // V446.0: Formel-Quelle
                    && customTrafficLights.m_DynPhaseWindowChanges < ushort.MaxValue)
                {
                    customTrafficLights.m_DynPhaseWindowChanges++;
                }
                for (int i = 0; i < customPhaseDataBuffer.Length; i++)
                {
                    CustomPhaseData phase = customPhaseDataBuffer[i];
                    if (trafficLights.m_CurrentSignalGroup == i + 1)
                    {
                        phase.m_TurnsSinceLastRun = 0;
                        phase.m_LowFlowTimer = 0;
                        phase.m_LowPriorityTimer = 0;
                    }
                    else
                    {
                        // V447.0 (Audit K3): Saettigung statt ushort-Wrap — eine Phase ohne Verkehr (Prio 0 im
                        // Priority-Modus) laeuft nie und zaehlt in ~15 Spieltagen bis 65535; der Wrap haette sie bei
                        // Verkehrsbeginn als "eben gelaufen" eingestuft (Fairness-Reset). Bit-identisch bis 65534.
                        if (phase.m_TurnsSinceLastRun < ushort.MaxValue)
                        {
                            phase.m_TurnsSinceLastRun++;
                        }
                    }
                    phase.m_Options &= ~CustomPhaseData.Options.EndPhasePrematurely;
                    customPhaseDataBuffer[i] = phase;
                }
                return true;
            }
            else if (trafficLights.m_State == TrafficLightState.Ongoing)
            {
                int currentSignalIndex = trafficLights.m_CurrentSignalGroup - 1;
                if (currentSignalIndex < 0 || currentSignalIndex >= customPhaseDataBuffer.Length)
                {
                    // V445.5 (Audit F-02, NONE-FENSTER): Ungueltiger Index im Ongoing. Realer Pfad: Phase im
                    // Editor ENTFERNT, waehrend sie lief — CallRemoveCustomPhase kuerzt den Buffer in
                    // GameManager.UpdateUI(), dieser Tick laeuft im LateUpdate DESSELBEN Frames noch mit dem
                    // alten CSG (PTLIS re-initialisiert erst im naechsten MainLoop); ausserdem Save-Korruption
                    // und TLE-Migration (CSG=0 im Ongoing). Bisher: State=None + return true =>
                    // UpdateLaneSignals(None) => JEDE Lane m_Signal=None = "keine Ampel" — Fahrzeuge aus ALLEN
                    // Richtungen fuhren frei (CarLaneSpeedIterator.IterateNextLane hat fuer None keinen case),
                    // und das bis zum naechsten Bucket-Tick dieser Node (64 Sim-Frames). Jetzt derselbe
                    // Neustart, den der None-Zweig oben im NAECHSTEN Tick ohnehin ausfuehrt (identische
                    // Formel-Quelle: Beginning, CSG=0, Next=GetNextSignalGroup(0)), nur einen Tick frueher —
                    // UpdateLaneSignals(Beginning) setzt die Next-Phase-Lanes Yield, alle anderen Stop. Kein
                    // None-Tick mehr. Der Beginning-Zweig oben (Next<=0 => None, "roll a new group") bleibt
                    // als Rueckfall unveraendert; Gegenstueck auf der Init-Seite: PTLIS zieht den Count-Guard
                    // seit V445.5 VOR ProcessLanes (ApplySignalGroupCountGuard).
                    // V450.1 (R-2, Sim-Seite der V450.0-F-B-Klasse — "Beginning, CSG=0" oben gilt bis V450.0):
                    // Ending statt Beginning, und CSG bleibt stehen. Der Beginning-Neustart war ein Hard-Cut:
                    // UpdateLaneSignals(Beginning) setzte jede Lane der (geloeschten) laufenden Phase, die nicht in
                    // der Next-Phase liegt, Go -> Stop ohne Gelb (Fahrzeuge in der Bremsdistanz fahren ueber Rot,
                    // Decomp CarLaneSpeedIterator.cs:411-422). Jetzt Ending mit Next = GetNextSignalGroup(0) (dieselbe
                    // Phasenwahl wie bisher: currentGroup 0 = Neustart) und Timer 0: UpdateLaneSignals(Ending) =>
                    // Go/Yield-Lanen ausserhalb Next SafeStop, in Next bleiben sie gruen, Rest Stop; danach Ending
                    // (2+ECT) -> Changing -> Beginning -> Ongoing(Next) regulaer. CSG wird NICHT genullt: die Lanes
                    // tragen in diesem Tick noch die ALTEN Masken (der Re-Init kommt erst im naechsten MainLoop), und
                    // nur mit dem alten CSG erkennt UpdateLaneSignal die Yield-Lanen der laufenden Phase
                    // (ExtraLaneSignal.m_YieldGroupMask & Bit(CSG)) — mit CSG=0 gingen sie Yield -> Stop (Hard-Cut).
                    // Der ungueltige CSG lebt genau bis zum Re-Init: dort greift der Count-Guard (CSG > Count) und
                    // setzt Ending/CSG=0/Next=1 (PTLIS ApplySignalGroupCountGuard, clearanceOnReset); Pass 2 fuehrt die
                    // hier gesetzten SafeStops weiter (Raeumzeit-Regel in CustomPhaseProcessor). Leser des CSG in der
                    // Zwischenzeit (hoechstens ein Render-Frame): SyncGroupSystem GetSafeCurrentPhase (> Count => 1, wie
                    // bei CSG 0), IsOngoingInPhase (State != Ongoing => false), IsCommittedToPhase (Next-basiert) —
                    // identisch zum Beginning-Neustart; UI-Leser pruefen Bits/Bounds (Overlay "1 << idx", GwDashboard
                    // 0..15, UIBindings Range-Check); CalculateFlow/CalculatePriority/AccumulateDynPhaseDemand treffen
                    // mit dem alten Bit keine Phase mehr (kein Index-Zugriff ueber CSG). Kommt kein Re-Init
                    // (Fremd-Schreiber), heilt der regulaere Ending -> Changing -> Beginning-Lauf CSG = Next. Der
                    // None-Zweig oben bleibt Beginning (dort gibt es keine gruene Lane zu raeumen).
                    trafficLights.m_State = TrafficLightState.Ending;
                    trafficLights.m_NextSignalGroup = GetNextSignalGroup(0, customPhaseDataBuffer, customTrafficLights, out _);
                    trafficLights.m_Timer = 0;
                    customTrafficLights.m_Timer = 0;
                    return true;
                }
                customTrafficLights.m_Timer++;
                CustomPhaseData phase = customPhaseDataBuffer[currentSignalIndex];
                
                // V421.01: Green Wave Check — BEIDE Bedingungen müssen erfüllt sein
                // Nur neutralisieren wenn Kreuzung tatsächlich in einer aktiven Gruppe ist
                bool isGreenWaveActive = customTrafficLights.IsGreenWaveMember(); // V446.0: Formel-Quelle

                // V442.74: Dynamic Phase Mode — targetDuration was already set by
                // CalculateDynamicPhaseDurations (EMA-smoothed proportional distribution).
                // Skip the per-tick formula and use the pre-calculated value directly.
                // V442.85: consume the target PURE — a consume-side multiplier here
                // bypassed the 90s cap (76s-Phase lief auf 266s, Zessons-Befund
                // Testrunde V442.84). V442.90: while the mode is active the takeover
                // holds the multiplier at 1.0 and Min/Max on the automation band
                // (8/90), so the clamp band is binding end-to-end by construction.
                bool isDynPhaseActive = customTrafficLights.m_DynamicPhaseMode > 0 && !isGreenWaveActive;
                // V443.15 V-4: Per-phase automation flag — a LOCKED phase uses the vanilla
                // formula for its target even while the mode runs on the intersection.
                // isDynPhaseActive stays kreuzungsweit for Sequential enforcement (GetNextSignalGroup,
                // useSequential) and the window counter (Beginning branch above, m_DynPhaseWindowChanges)
                // — V445.4: method/branch names instead of the stale line numbers "Z. 1075"/"Z. 991".
                // Only the target source, flow-ramp grace, low-flow grace, and write-back switch per phase.
                bool isPhaseAutomated = isDynPhaseActive
                    && (phase.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) == 0;
                // V445.9 (Teil 1a, Zessons-Entscheid zur V445.8-Designfrage): REINER Sequential-Modus = User-Flag ohne
                // GW (eigener Festzeit-Zweig unten, V443.51) und ohne aktive Selbstjustierung (die erzwingt Sequential
                // nur zur LAUFZEIT und hat eigene Target-Semantik: automatisierte Phasen fixes Target ohne Karenz,
                // LOCKED-Phasen Vanilla-Formel MIT Karenzen, V443.15 V-4 — beides unveraendert). Konsumenten: der
                // Sequential-Festzeit-Zweig (unten) und die Karenz-Ausnahmen im Target-Zweig (V445.8). Vorher lebte die
                // Variable lokal im Target-Zweig (V445.8) — gleiche Bedingung, der GW-Term war dort implizit (GW-Zweig davor).
                bool isPlainSequential = customTrafficLights.m_UseSequentialPhases && !isGreenWaveActive && !isDynPhaseActive;
                float targetDuration;
                if (isPhaseAutomated)
                {
                    targetDuration = phase.m_TargetDuration;
                }
                else
                {
                    // V113: Bei Green Wave den TargetDurationMultiplier neutralisieren
                    // User-Einstellung wird ignoriert damit Sync-Timing vorhersagbar bleibt
                    /*float effectiveTargetDurationMultiplier = isGreenWaveActive ? 1.0f : phase.m_TargetDurationMultiplier;
                    targetDuration = 10f * (phase.AverageCarFlow() + (float)(phase.m_TrackLaneOccupied * 0.5)) * effectiveTargetDurationMultiplier;*/
                    targetDuration = phase.m_MinimumDuration;
                    // V443.15 N-10: Write-back for locked phases (user sees live vanilla target)
                    // AND for mode==0 (original behavior). The GW+mode hybrid tick (mode>0
                    // but !isDynPhaseActive because isGreenWaveActive) also writes back for
                    // LOCKED phases (isLocked wins) — harmless (vanilla value on vanilla target,
                    // 1 tick, then healing dissolves the hybrid). Flex-phase DynPhase-EMA targets
                    // are protected: mode>0 && !isLocked = no write-back.
                    bool isLocked = (phase.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0;
                    if (customTrafficLights.m_DynamicPhaseMode == 0 || isLocked)
                    {
                        phase.m_TargetDuration = targetDuration;
                    }
                }
                bool preferChange = false;
                if (customTrafficLights.m_Timer <= phase.m_MinimumDuration)
                //if (customTrafficLights.m_Timer < phase.m_MinimumDuration)
                {
                    phase.m_LowFlowTimer = 0;
                    phase.m_LowPriorityTimer = 0;
                }
                
                /*
                // V443.51 GW-FESTZEIT: Gruene-Welle-Mitglieder enden deterministisch bei Min+1 —
                // unabhaengig von Prioritaet, Verkehrsfluss (targetDuration) und MaximumDuration.
                // Vorher (3.2.1-identisch): Prio>0 → Min+4 (3-Tick-LowFlow-Karenz, target bei GW
                // ~1-5 Ticks = wirkungslos), Prio==0 → Min+1/Min+2, Tram → target+4. Ergebnis:
                // verkehrsabhaengiger Jitter von 0-3 Ticks je Phase zwischen REF und Non-REF, der
                // ueber die Zwischenphasen akkumulierte (Log 2026-09-08 G12: Eintritts-Versatz
                // P2 2,7 → P3 4,9 → P4 6,9 Ticks; Endwerte REF 18 vs Non-REF 21 = Min+1 vs Min+4).
                // Mit Festzeit: alle Mitglieder = Min+1 → Jitter = 0.
                // Greift auch ausserhalb des Zeitfensters (Mitgliedschafts-basiert, konsistent mit
                // V113-Multiplikator-Neutralisierung, selbe isGreenWaveActive-Bedingung).
                // targetDuration-Write-back (isLocked-Block oben — V445.9: Zeilen-Ref ersetzt) bleibt aktiv — Wert
                // ohne Konsument bei GW, wird aber von der UI bei mode==0 gelesen.
                else if (isGreenWaveActive)
                {
                    preferChange = true;
                    phase.m_LowFlowTimer = 0;
                    phase.m_LowPriorityTimer = 0;
                }
                // V445.9 SEQUENTIAL-FESTZEIT (Teil 1a + 5.5; Zessons-Erwartung: "bei 1x wechselt die Phase DIREKT nach
                // Min+1, erst > 1x verlaengert der Verkehr"): Im REINEN Sequential-Modus endet die Phase bei Min+1, wenn
                // der Multiplikator <= 1 steht ODER niemand die Phase braucht (m_Priority == 0 = kein Fahrzeug in Signal-
                // Reichweite; die Petition wird auch bei GRUEN gesetzt — Decomp CarLaneSpeedIterator.cs:398-408 setzt
                // needSignal=true VOR dem Signal-switch —, eine fliessende Phase traegt also Prio > 0). Nur Multiplikator
                // > 1 UND Verkehr erreicht den Target-Zweig darunter (V445.8: ohne Karenzen, MaximumDuration deckelt).
                // WARUM die V445.8-Variante (target wirkt auch bei 1x) nicht reichte — am Decomp nachgerechnet:
                // target = 10 x AverageCarFlow x mult; AverageCarFlow = 3-Tick-Mittel von m_CarFlow.x, und m_CarFlow.x
                // ist je gruener Signal-Lane ~0,125 x t_Tageszeit x (gefahrene Strecke / Lane-Laenge) je Tick
                // (CarNavigationSystem.cs:2171-2185: LaneFlow.m_Next.y += Strecke/Laenge je Fahrzeug; TrafficFlowSystem.cs
                // :68-74: EMA mit t x 0,125; CalculateFlow nimmt das Delta dieser EMA-Vorschau x 64/diffFrame). Ein
                // Fahrzeug mit 10 m/s auf einer 25-m-Knotenlane liefert ~0,05/Tick; vier Fahrzeuge gleichzeitig in der
                // Kreuzung ~0,2 => target ~2 Ticks, dichte Kolonne ~5 Ticks, und JEDE Gleis-Lane mit Petition addiert
                // 0,5 x 10 = 5 Ticks (V443.49: genau dieser Term trieb den GW-Drift an Tram-Kreuzungen). Gegen das
                // CPD-Default-Minimum 2 und an Tram-Phasen ueberschreitet target das Minimum also auch bei 1x => ohne
                // diesen Zweig keine Festzeit. Prio-0-Phasen liefen hier bisher ueber den LowPriorityTimer-Pfad (Min+2):
                // im Sequential-Modus gibt es kein Phasen-RENNEN, die 1-Tick-Hysterese hatte keinen Entscheidungs-Nutzen
                // — jetzt einheitlich Min+1 (im Priority-Modus bleibt der Pfad, dort schuetzt er vor Flackern).
                // Priority-Modus, DynPhase und GW sind durch isPlainSequential ausgeschlossen (Definition oben);
                // mult < 1 faellt bewusst mit unter die Festzeit (ein kleinerer Multiplikator kann nicht kuerzer als
                // Min+1 werden — Monotonie zum 1x-Verhalten). Loca-Hinweis fuer das Panel (Max/Ziel/Multiplikator sind
                // im Sequential-Modus erst ab > 1x wirksam) ist offen, s. Report V445_9.
                else if (isPlainSequential && (phase.m_TargetDurationMultiplier <= 1f || phase.m_Priority <= 0))
                {
                    preferChange = true;
                    phase.m_LowFlowTimer = 0;
                    phase.m_LowPriorityTimer = 0;
                }
                // V422.10: In Sequential Mode bekommt jede Phase mit Verkehr (Priority > 0) den
                // Extended-Duration-Pfad — unabhängig von der Priorität anderer Phasen.
                // Ohne dies wird die Phase sofort abgewürgt sobald preferChange = true,
                // weil GetNextSignalGroup im Sequential Mode IMMER eine andere Phase zurückgibt.
                // V442.96: isDynPhaseActive erzwingt Sequential zur Laufzeit (GetNextSignalGroup)
                // — dieselbe Bedingung muss auch HIER den Extended-Pfad öffnen, sonst stirbt
                // jede Nicht-Top-Priority-Phase im LowPriorityTimer-Pfad, bevor sie ihr
                // berechnetes Target leben kann.
                // V445.9: im reinen Sequential-Modus kommt nur noch Multiplikator > 1 UND Prio > 0 hier an
                // (Festzeit-Zweig davor), der Target-Pfad gilt dort also genau fuer "Verkehr verlaengert".
                else if (phase.m_Priority > 0 && (customTrafficLights.m_UseSequentialPhases || isDynPhaseActive || phase.m_Priority >= MaxPriority(customPhaseDataBuffer)))
                {
                    // V442.82 (Option A, Zessons-GO): ANLAUF-KARENZ gegen das Kaltstart-Rennen.
                    // targetDuration = 10 x AverageCarFlow x mult — aber der 3-Tick-Flow-Ring
                    // wird waehrend Rot jeden Tick genullt und die Vanilla-LaneFlow-EMA hinkt
                    // dem realen Anfahren nach: bei Phasenstart ist der gemessene Fluss ~0,
                    // egal wie viel Verkehr wartet => target ~0, egal welcher Multiplikator.
                    // Der Timer laeuft ab Tick 1 — die Phase verlor das Rennen und starb kurz
                    // nach dem Minimum ("Multiplikatoren greifen nie", Zessons-Empirie).
                    // Die Karenz schiebt NUR das LowFlow-URTEIL auf, bis die Messkette liefern
                    // KANN (1 Tick Gelb-Nullmessung + 3 Ticks Ring-Fuellung + EMA-Nachlauf).
                    // Die Phase ist waehrenddessen normal gruen; MaxDuration (Check oben)
                    // schlaegt die Karenz IMMER. Kein Effekt bei: MinDuration >= 5 (Karenz im
                    // Schatten), priority == 0 (anderer Pfad), GW (Sync-Timing unantastbar,
                    // mult ist dort eh neutralisiert), DynPhase AUTOMATED phases (target
                    // vorberechnet, kein Kaltstart — dort gilt der V442.76-Sofort-Wechsel),
                    // V445.8: reiner Sequential-Modus (kein Rennen — s. isPlainSequential oben; V445.9: diesen Zweig
                    // erreicht Sequential nur noch mit Multiplikator > 1 und Prio > 0, sonst Festzeit-Zweig davor).
                    // V443.15: LOCKED DynPhase-Phasen bekommen die Karenz (Vanilla-Formel).
                    // 1 Tick = 64/60 s ~= 1,07 s real bei Speed 1 (V442.81-Einheiten-Beweis);
                    // Karenz = 5 Ticks ~= 5,3 s SIM-Zeit (skaliert korrekt mit Spielgeschwindigkeit).
                    const uint FLOW_RAMP_TICKS = 5;
                    // V445.8 (Zessons-Ingame-Befund "Sequential laeuft Min+4 statt Min+1"): Im REINEN Sequential-Modus
                    // (User-Flag, kein GW — der hat den else-if-Zweig darueber —, keine aktive Selbstjustierung) entfallen
                    // die beiden MESS-Karenzen dieses Zweigs: die 5-Tick-Anlauf-Karenz (V442.82, oben) und die 3-Tick-
                    // LowFlow-Karenz (V442.76, unten). Beide existieren, damit die Flow-Messkette im PRIORITY-Modus das
                    // Phasen-RENNEN nicht verliert (dort stirbt eine Phase, sobald eine andere hoehere Prioritaet traegt).
                    // Im Sequential-Modus gibt es kein Rennen — GetNextSignalGroup liefert im Sequential-Zweig current+1
                    // (Manual-Override ausgenommen) —, die Karenzen hielten jede Phase nur 3 Ticks (bei Min < 5 bis zu 5)
                    // ueber ihr Urteil hinaus gruen, ohne dass eine Entscheidung davon abhing (~3,2 s je Phase, ingame
                    // bestaetigt). Jetzt: Timer > Min UND Timer > targetDuration => sofort Ending; ohne Verkehr also Min+1
                    // (wie die GW-Festzeit V443.51), mit Verkehr target+1 statt target+4, MaximumDuration deckelt wie bisher.
                    // BEWUSSTE ABWEICHUNG vom Auftragstext "preferChange sofort" (Report V445_8_Final_Pass_Report.md
                    // §A-2): der targetDuration-/MaximumDuration-Pfad BLEIBT im Sequential-Modus wirksam — V422.10 (Kommentar
                    // am Zweig-Kopf) hat ihn dort bewusst geoeffnet, TTE_Brain V442.80 dokumentiert "im Sequential-Modus
                    // werden Targets voll gelebt", und die UI zeigt Max-/Ziel-Slider und Multiplikator weiterhin (nur die
                    // AUSWAHL-Slider tragen "im Sequentiellen Modus ohne Einfluss"). Soll Sequential eine reine Festzeit
                    // wie GW werden (Min+1 IMMER), genuegt "if (isPlainSequential) preferChange = true;" VOR dem Max-Check
                    // — dann aber mit Loca-Nachzug (Max/Ziel/Multiplikator im Sequential-Modus wirkungslos).
                    // V445.9: Designfrage ENTSCHIEDEN (Zessons) — Festzeit bei Multiplikator <= 1 oder Prio 0 (eigener
                    // Zweig VOR diesem, dort auch die Decomp-Rechnung), Target-Pfad hier nur noch bei > 1x mit Verkehr.
                    // isPlainSequential ist seit V445.9 oben neben isPhaseAutomated deklariert (zwei Konsumenten).
                    if (customTrafficLights.m_Timer >= phase.m_MaximumDuration)
                    {
                        preferChange = true;
                    }
                    else if (customTrafficLights.m_Timer <= targetDuration
                        || (!isPhaseAutomated && !isGreenWaveActive && !isPlainSequential && !isDynPhaseActive && customTrafficLights.m_Timer <= FLOW_RAMP_TICKS))
                    {
                        // V443.15 V-4: !isPhaseAutomated (was !isDynPhaseActive) — locked phases
                        // use the vanilla formula and NEED the cold-start grace (flow ring is
                        // empty at phase start). Without this, locked phases die at Min+2 ticks.
                        // V445.9b (Zessons-Ingame-Befund "locked DynPhase-Phasen +4s"): DynPhase erzwingt Sequential
                        // (V442.96) — kein Phasen-Rennen, Ramp-Karenz ueberfluessig. Konsistent mit isPlainSequential.
                        phase.m_LowFlowTimer = 0;
                    }
                    // V442.76: The 3-tick low-flow grace period exists for the VANILLA model,
                    // where targetDuration is recomputed from live flow every tick — 3 ticks
                    // below the timer means "flow has genuinely dried up". Dort ist sie zugleich
                    // die KALTSTART-RETTUNG: die Flow-Messkette startet bei Phasenbeginn leer
                    // (3-Tick-Ring wurde waehrend Rot genullt) und braucht ~3 Ticks zum Fuellen.
                    // In DynPhase mode the target is FIXED for the whole window, so the grace
                    // period measured nothing and just added a systematic ~+4s bias.
                    // V443.15 V-4: locked phases need the grace (vanilla formula).
                    // V445.8: im reinen Sequential-Modus ebenfalls uebersprungen — kein Rennen, derselbe
                    // ~+3-Tick-Bias je Phase ohne Entscheidungs-Nutzen (Begruendung an isPlainSequential oben).
                    // V445.9b: !isDynPhaseActive hinzugefuegt — DynPhase-locked Phasen brauchen die Grace nicht
                    // (Sequential erzwungen, kein Rennen; Formel-Spiegel zur Ramp-Karenz oben).
                    else if (!isPhaseAutomated && !isPlainSequential && !isDynPhaseActive && phase.m_LowFlowTimer < 3)
                    {
                        phase.m_LowFlowTimer++;
                    }
                    else
                    {
                        preferChange = true;
                    }
                    phase.m_LowPriorityTimer = 0;
                }
                else if (phase.m_Priority < MaxPriority(customPhaseDataBuffer))
                {
                    if (phase.m_LowPriorityTimer >= 1)
                    {
                        preferChange = true;
                    }
                    phase.m_LowPriorityTimer++;
                }*/

                else
                {
                    preferChange = true;
                }
                if ((phase.m_Options & CustomPhaseData.Options.EndPhasePrematurely) != 0)
                {
                    preferChange = true;
                }
                if (customTrafficLights.m_ManualSignalGroup > 0 && customTrafficLights.m_ManualSignalGroup != trafficLights.m_CurrentSignalGroup)
                {
                    preferChange = true;
                }
                customPhaseDataBuffer[currentSignalIndex] = phase;
                byte nextGroup = GetNextSignalGroup(trafficLights.m_CurrentSignalGroup, customPhaseDataBuffer, customTrafficLights, out var linked);

                /*
                // V442.47: GW-Synchronwechsel — Entity an phaseBeforeSync, gerade fuer P1 freigegeben
                // (avoidPhase=0): SOFORT wechseln (GO-Tick). Deckt Timer == MinDuration ab, wenn
                // der V443.51-Festzeit-Zweig (oben) erst bei Timer > Min greift. Bei normalem
                // Phasen-Durchlauf (nextGroup != syncPhase) kein Einfluss.
                // V443.51: Mit GW-Festzeit (A1, oben) setzt preferChange=true bei Timer > Min
                // fuer ALLE Zwischenphasen. Dieser Block hier bleibt fuer den GO-Tick (Timer == Min)
                // relevant: die Festzeit greift erst bei Min+1, der GO-Tick bei Min.
                if (!preferChange && isGreenWaveActive
                    && customTrafficLights.m_AvoidSignalGroup == 0
                    && nextGroup != trafficLights.m_CurrentSignalGroup
                    && customTrafficLights.m_Timer >= phase.m_MinimumDuration)
                {
                    // V443.13 HOTFIX: Sync-Phase ist IMMER P1 — hardcoded wie
                    // SyncGroupSystem.GetEffectiveSyncPhase. Die alte Berechnung aus
                    // m_SyncPhaseIndex erzeugte den GW-Deadlock bei non-zero Werten.
                    byte syncPhase = 1;
                    if (nextGroup == syncPhase)
                    {
                        preferChange = true;
                    }
                }*/

                if (preferChange && nextGroup != trafficLights.m_CurrentSignalGroup)
                {
                    trafficLights.m_State = TrafficLightState.Ending;
                    trafficLights.m_NextSignalGroup = nextGroup;
                    // V443.55: Timer-Reset fuer Extra Clear Time — ALLE Kreuzungen (auch GW).
                    // V443.48/50 hatte den Reset fuer GW uebersprungen (GW-bypass machte den Timer
                    // irrelevant). V443.55 entfernt den Bypass: GW nutzt jetzt denselben ECT-Timer
                    // wie alle anderen. trafficLights.m_Timer ist beim Ending-Eintritt IMMER 0
                    // (gesetzt bei Beginning→Ongoing im Beginning-Zweig — V445.9: Zeilen-Ref ersetzt —, im Ongoing NICHT inkrementiert — nur
                    // customTrafficLights.m_Timer wird dort hochgezaehlt). Der Reset ist EXPLIZIT
                    // statt implizit, als Defense-in-Depth.
                    trafficLights.m_Timer = 0;
                    if (linked)
                    {
                        for (int i = trafficLights.m_CurrentSignalGroup; i < trafficLights.m_NextSignalGroup - 1; i++)
                        {
                            CustomPhaseData nextPhase = customPhaseDataBuffer[i];
                            if (nextPhase.m_Priority <= 0)
                            {
                                nextPhase.m_TurnsSinceLastRun = 0;
                                customPhaseDataBuffer[i] = nextPhase;
                            }
                        }
                    }
                    return true;
                }
                return false;
            }
            else if (trafficLights.m_State == TrafficLightState.Ending)
            {
                // V443.55: GW-Bypass ENTFERNT — GW-Kreuzungen nutzen jetzt denselben ECT-Timer
                // wie alle anderen. Vorher (V443.50): 1-Tick-SOFORT-Ending fuer GW (3.2.1-Legacy).
                // Jetzt: Ending-Basis 2 Ticks (Vanilla-Standard) + ECT (0-5 User-Slider).
                // Uebergang = Ending(2+ECT) + Changing(1) + Beginning(1) = 4+ECT Ticks.
                // Formel-Quelle: SGS.m_GwTransitionTicks (V443.55, dynamisch aus Settings).
                // CSG bleibt waehrend des GESAMTEN Uebergangs auf der ALTEN Phase (CSG-Luege).
                // Der SGS nutzt seit V443.51 IsOngoingInPhase statt CSG-only → die Spanne wird
                // KOMPLETT ausgeblendet, unabhaengig von der Ending-Dauer [SICHER am Code].
                // Bei ECT=0: 1 Tick LAENGER als der alte Bypass (4 statt 3) = Vanilla-Konformitaet.
                if (++trafficLights.m_Timer < (2 + extraClearTicks))
                    return false;
                trafficLights.m_State = TrafficLightState.Changing;
                return true;
            }
            else if (trafficLights.m_State == TrafficLightState.Changing)
            {
                trafficLights.m_State = TrafficLightState.Beginning;
                return true;
            }
            return false;
        }

        // V445.9 (Perf, Teil 1b): laneSignals (vorgefilterte Signal-Liste des Jobs) statt des SubLane-Buffers — Begruendung
        // in CountApproachQueues; Semantik identisch (die alte Schleife uebersprang jede Lane ohne LaneSignal).
        public static void CalculateFlow(PatchedTrafficLightSystem.UpdateTrafficLightsJob job, int unfilteredChunkIndex, NativeList<Entity> laneSignals, TrafficLights trafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            float4 timeFactors = job.m_ExtraData.m_TimeFactors * 0.125f;
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData customPhaseData = customPhaseDataBuffer[i];
                customPhaseData.m_CarFlow.z = customPhaseData.m_CarFlow.y;
                customPhaseData.m_CarFlow.y = customPhaseData.m_CarFlow.x;
                customPhaseData.m_CarFlow.x = 0f;
                customPhaseDataBuffer[i] = customPhaseData;
            }
            for (int s = 0; s < laneSignals.Length; s++)
            {
                Entity subLaneEntity = laneSignals[s];
                float4 newDistance = 0f;
                float4 newDuration = 0f;
                float4 oldDistance = 0f;
                float4 oldDuration = 0f;
                float4 diffDistance = 0f;
                float4 diffDuration = 0f;
                uint newFrame = job.m_ExtraData.m_Frame;
                uint oldFrame = 0;
                uint diffFrame = 0;

                LaneSignal laneSignal = job.m_LaneSignalData[subLaneEntity]; // V445.9: Liste = Lanes MIT Signal (kein TryGet)
                if (!job.m_ExtraTypeHandle.m_LaneFlow.TryGetComponent(subLaneEntity, out var laneFlow))
                {
                    continue;
                }
                if ((laneSignal.m_GroupMask & (1 << trafficLights.m_CurrentSignalGroup - 1)) == 0)
                {
                    continue;
                }

                newDistance = math.lerp(laneFlow.m_Distance, laneFlow.m_Next.y, timeFactors);
                newDuration = math.lerp(laneFlow.m_Duration, laneFlow.m_Next.x, timeFactors);

                // V442.79: LaneFlowHistory is a pure runtime delta anchor (no longer
                // serialized — see component comment). On miss (fresh lane, or first tick
                // after load since old-save blocks are skipped by the engine) the anchor is
                // created and the flow CONTRIBUTION below is skipped for this one tick —
                // a delta against 0 would be arbitrary, not a measurement.
                // (The V442.78 LFH-2 re-construction became obsolete with the schema field's
                // removal: default(T) and new are identical now.)
                bool hasHistory = job.m_ExtraTypeHandle.m_LaneFlowHistory.TryGetComponent(subLaneEntity, out LaneFlowHistory laneFlowHistory);
                if (hasHistory)
                {
                    oldDistance = laneFlowHistory.m_Distance;
                    oldDuration = laneFlowHistory.m_Duration;
                    oldFrame = laneFlowHistory.m_Frame;
                }

                diffDistance = newDistance - oldDistance;
                diffDuration = newDuration - oldDuration;
                diffFrame = newFrame - oldFrame;

                laneFlowHistory.m_Distance = newDistance;
                laneFlowHistory.m_Duration = newDuration;
                laneFlowHistory.m_Frame = newFrame;

                // V443.50 REVERT (war V443.39 C-3): Zurueck auf ECB statt direktem Write.
                // Der C-3-RW-Lookup war NICHT die Ursache des GW-Versatzes (Test 8 widerlegte es,
                // s. ExtraTypeHandle.cs Revert-Kommentar). Revert ist konservativ und stellt die
                // 3.2.1-ECB-Semantik und Dependency-Chain wieder her.
                // Reihenfolge: CalculateFlow VOR UpdateFlowHistory (PTLS:166/169, 3.2.1-identisch).
                // V445.4 (Audit N-7/F-12): AddComponent(entity, value) setzt den Wert bereits — das
                // frueher UNBEDINGT folgende SetComponent war im !hasHistory-Fall ein zweiter ECB-Eintrag
                // je Lane (EndFrameBarrier-Playback). Jetzt entweder/oder; Semantik identisch.
                if (!hasHistory)
                {
                    job.m_CommandBuffer.AddComponent(unfilteredChunkIndex, subLaneEntity, laneFlowHistory);
                }
                else
                {
                    job.m_CommandBuffer.SetComponent(unfilteredChunkIndex, subLaneEntity, laneFlowHistory);
                }

                int group = trafficLights.m_CurrentSignalGroup - 1;
                // V445.7 (Defensive Tiefe): "group >= 0" explizit. Bei CSG == 0 (Beginning nach Reset/Load/Count-Guard —
                // V450.1: der Count-Guard-Neustart ist jetzt Ending, CSG ebenfalls 0)
                // ist group == -1; eine Lane kam bisher nur deshalb nie hierher, weil das Masken-Gate oben "1 << -1"
                // rechnet (C#: Shift-Count & 31 => 1 << 31 == int.MinValue; ushort-Maske & int.MinValue == 0 => continue).
                // Ein Buffer-Zugriff mit -1 in Burst (im Spiel keine Bounds-Checks) waere ein Fremdspeicher-Lesen/-Schreiben
                // — der Guard macht die Absicht lesbar, statt sie an der Shift-Semantik haengen zu lassen. Ergebnis identisch.
                if (hasHistory && group >= 0 && group < customPhaseDataBuffer.Length && diffFrame > 0)
                {
                    CustomPhaseData customPhaseData = customPhaseDataBuffer[group];
                    // V425.02: Nur Distance verwenden (Meter) — Duration (Sekunden) hat andere Einheit
                    // V443.44 (Risiko-Audit): max(..., 0) statt abs(...). Vanillas TrafficFlowSystem
                    // (Decomp TrafficFlowSystem.cs:72-74, Intervall 512 x 16 UpdateFrame-Buckets) lerpt
                    // m_Distance gegen m_Next.y und NULLT m_Next — unser lerp(Distance, Next.y, t) faellt
                    // dabei von D' auf (1-t)*D' zurueck, d.h. ALLE vier Komponenten des Diffs sind <= 0.
                    // abs() machte daraus einen positiven Phantom-Beitrag (Groesse t*D', 1 Tick je Lane
                    // und Rotation); jetzt zaehlt dieser Tick 0 — der reale Zuwachs ist nach der Rotation
                    // nicht rekonstruierbar (Next.y wurde geloescht). Schwesterstelle UpdateFlowHistory
                    // klemmt seit V426.61 je Komponente (dd = max(cur - anchor, 0)).
                    float totalDiff = math.max(Max(diffDistance), 0f);
                    customPhaseData.m_CarFlow.x += totalDiff * (64f / (float)diffFrame); // 64 frames per traffic light tick
                    customPhaseDataBuffer[group] = customPhaseData;
                }
            }
        }

        // V445.9 (Perf, Teil 1b — Vergleich mit Vanilla TrafficLightSystem.GetNextSignalGroup, Decomp :360-397: dort je
        // Signal-Lane EIN Lookup + Reset, keine Typ-Lookups): (a) Iteration ueber laneSignals (vorgefilterte Signal-
        // Liste des Jobs, Begruendung in CountApproachQueues) statt des SubLane-Buffers mit TryGet-Miss je signalfreier
        // Lane; (b) die Lane-TYP-Lookups (CarLane, ExtraLaneSignal + Quell-CarLane, TrackLane, PedestrianLane +
        // IsConfigurableCrosswalk mit Overlap-Scan, SecondaryLane) EINMAL je Lane statt je PHASE — keine dieser
        // Komponenten aendert sich innerhalb der Phasen-Schleife, nur die Zaehler/Prio je Phase. Vorher bei 4 Phasen
        // bis zu 4 x 7 Lookups plus 4 Overlap-Scans je Lane mit Petition; jetzt 7 Lookups plus 1 Scan. Ergebnis
        // bit-identisch: die min/max-Ketten laufen je Phase in derselben Reihenfolge auf denselben Bool-Ergebnissen,
        // der V445.7-Scope (lanePriority je Phase frisch) bleibt. (c) Lanes ohne Maske ueberspringen die Typ-Lookups
        // (die Phasen-Schleife haette fuer sie nichts geschrieben).
        public static void CalculatePriority(PatchedTrafficLightSystem.UpdateTrafficLightsJob job, NativeList<Entity> laneSignals, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData customPhaseData = customPhaseDataBuffer[i];
                customPhaseData.m_CarLaneOccupied = 0;
                customPhaseData.m_PublicCarLaneOccupied = 0;
                customPhaseData.m_TrackLaneOccupied = 0;
                customPhaseData.m_PedestrianLaneOccupied = 0;
                customPhaseData.m_BicycleLaneOccupied = 0; // V126: Bicycle Support
                customPhaseData.m_Priority = 0;
                customPhaseDataBuffer[i] = customPhaseData;
            }
            for (int s = 0; s < laneSignals.Length; s++)
            {
                Entity subLaneEntity = laneSignals[s];
                LaneSignal laneSignal = job.m_LaneSignalData[subLaneEntity]; // V445.9: Liste = Lanes MIT Signal (kein TryGet)

                Entity lanePetitioner = laneSignal.m_Petitioner;
                int laneSignalPriority = laneSignal.m_Priority; // V445.7: unveraenderter Signal-Wert — je Phase frisch uebernommen (s. Schleife)

                laneSignal.m_Petitioner = Entity.Null;
                laneSignal.m_Priority = laneSignal.m_Default;
                job.m_LaneSignalData[subLaneEntity] = laneSignal;

                if (job.m_ExtraTypeHandle.m_MasterLane.HasComponent(subLaneEntity))
                {
                    continue;
                }
                if (lanePetitioner == Entity.Null)
                {
                    continue;
                }
                if (laneSignal.m_GroupMask == 0)
                {
                    continue; // V445.9 (c): in keiner Phase — nichts zu zaehlen
                }

                // V445.9 (b): Lane-Typ EINMAL je Lane (s. Methodenkopf). Die Bedingungs-Ketten sind die bisherigen
                // verschachtelten ifs, nur aus der Phasen-Schleife gehoben.
                bool isCarLane = job.m_ExtraTypeHandle.m_CarLane.HasComponent(subLaneEntity);
                bool isPublicCarLane = false;
                if (isCarLane
                    && job.m_ExtraTypeHandle.m_ExtraLaneSignal.TryGetComponent(subLaneEntity, out var extraLaneSignal)
                    && extraLaneSignal.m_SourceSubLane != Entity.Null
                    && job.m_ExtraTypeHandle.m_CarLane.TryGetComponent(extraLaneSignal.m_SourceSubLane, out var sourceCarLane))
                {
                    isPublicCarLane = (sourceCarLane.m_Flags & CarLaneFlags.PublicOnly) != 0;
                }
                bool isTrackLane = job.m_ExtraTypeHandle.m_TrackLane.HasComponent(subLaneEntity);
                // V443.37 (F2+M2): Nach M2 hat ein Ghost KEIN LaneSignal und erreicht diese Stelle nicht (die Liste
                // enthaelt nur Signal-Lanes). Die kontextlose IsConfigurableCrosswalk-Ueberladung (ohne Edge-Zuordnung)
                // bleibt als Defense-in-Depth gegen Alt-Signale.
                // V443.28 (GC-1-Abschluss): Tram-Querungen (Crosswalk+Unsafe MIT Track-Overlap) tragen
                // seit V443.37 ein regulaeres LaneSignal (Ghost-Block im Init hat sie NICHT entfernt,
                // weil RemoveCrosswalk dort nie gesetzt ist); ihr Fussgaenger-Druck kommt hier an.
                bool isConfigurableCrosswalk = job.m_ExtraTypeHandle.m_PedestrianLane.TryGetComponent(subLaneEntity, out var pedestrianLane)
                    && C2VM.TrafficToolEssentials.Utils.NodeUtils.IsConfigurableCrosswalk(pedestrianLane, subLaneEntity, job.m_ExtraTypeHandle.m_LaneOverlap, job.m_ExtraTypeHandle.m_TrackLane);
                // V126: Bicycle Lane Support - SecondaryLane = Bicycle Lane. V445.9 [SICHER am Decomp]: Node-Secondary-Lanen
                // (SecondaryLaneSystem) tragen nie ein LaneSignal (Vollgrep "LaneSignal" in SecondaryLaneSystem.cs = 0) und
                // stehen damit nie in laneSignals — der Zweig ist eine billige Mauer (ein HasComponent je Lane), s. CPD-Doku.
                bool isSecondaryLane = job.m_ExtraTypeHandle.m_SecondaryLane.HasComponent(subLaneEntity);

                for (int i = 0; i < customPhaseDataBuffer.Length; i++)
                {
                    if ((laneSignal.m_GroupMask & (1 << i)) == 0)
                    {
                        continue;
                    }

                    CustomPhaseData customPhaseData = customPhaseDataBuffer[i];
                    // V445.7 (Scope-Fix, Legacy seit dem C2VM-Ursprung): lanePriority je PHASE frisch aus dem Signal.
                    // Vorher lebte die Variable AUSSERHALB der Phasen-Schleife, und die Anpassungen einer Phase —
                    // max(.,104) bei PrioritisePublicCar/PrioritisePedestrian, min(.,100) ohne PrioritiseTrack bzw.
                    // ohne PrioritisePublicCar — leakten in jede weitere Phase derselben Lane: eine Tram-Lane (Signal-
                    // Prio 104) in P1 OHNE und P2 MIT PrioritiseTrack kam in P2 mit 100 statt 104 an; eine Ped-Lane
                    // trug ihre 104 aus einer Prio-Phase in jede Nicht-Prio-Phase. Bei identischen Optionen aller
                    // Phasen (Default) sind die min/max-Ketten idempotent => bit-identisches Ergebnis; nur gemischte
                    // Optionen aendern sich — hin zu dem, was das Panel je Phase verspricht (Optionen unabhaengig).
                    int lanePriority = laneSignalPriority;

                    if (isCarLane)
                    {
                        customPhaseData.m_CarLaneOccupied++;
                        if (isPublicCarLane)
                        {
                            customPhaseData.m_PublicCarLaneOccupied++;
                            if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritisePublicCar) != 0)
                            {
                                lanePriority = math.max(lanePriority, 104); // 104 is the priority for trams
                            }
                            else
                            {
                                lanePriority = math.min(lanePriority, 100); // 100 is the default priority
                            }
                        }
                    }
                    if (isTrackLane)
                    {
                        customPhaseData.m_TrackLaneOccupied++;
                        if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritiseTrack) == 0)
                        {
                            // Do not lower priority for trains, as they do not stop for signals
                            // 110 is the priority for trains
                            if (lanePriority < 110)
                            {
                                lanePriority = math.min(lanePriority, 100); // 100 is the default priority
                            }
                        }
                    }
                    if (isConfigurableCrosswalk)
                    {
                        customPhaseData.m_PedestrianLaneOccupied++;
                        if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritisePedestrian) != 0)
                        {
                            lanePriority = math.max(lanePriority, 104); // 104 is the priority for trams
                        }
                    }
                    if (isSecondaryLane)
                    {
                        customPhaseData.m_BicycleLaneOccupied++;
                        if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritiseBicycle) != 0)
                        {
                            lanePriority = math.max(lanePriority, 104); // 104 is the priority for trams/buses
                        }
                    }

                    customPhaseData.m_Priority = math.max(customPhaseData.m_Priority, lanePriority);

                    customPhaseDataBuffer[i] = customPhaseData;
                }
            }
        }

        public static byte GetNextSignalGroup(byte currentGroup, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer, CustomTrafficLights customTrafficLights, out bool linked)
        {
            linked = false;
            
            // Manual signal group override - highest priority
            if (customTrafficLights.m_ManualSignalGroup > 0 && customTrafficLights.m_ManualSignalGroup - 1 < customPhaseDataBuffer.Length)
            {
                return customTrafficLights.m_ManualSignalGroup;
            }
            
            // ========================================
            // SEQUENTIAL MODE (for Green Wave sync)
            // ========================================
            // When enabled, phases progress in strict order: 1→2→3→4→1
            // This is REQUIRED for Green Wave synchronization to work correctly!
            // Also respects AvoidSignalGroup to prevent entering sync phase too early.
            //
            // V442.45: Bei aktivem GW-Sync mit avoidPhase IMMER Sequential erzwingen.
            // Priority-Reihenfolge mit avoidPhase fuehrt zu Phasen-Oszillation (Deadlock-Klasse):
            // Entity an phaseBeforeSync (P3), avoidPhase=P1: bestGroup=P1 (blockiert) ->
            // secondBest=P2 -> Wechsel P3->P2 -> Timer=0. In P2: bestGroup=P1 (blockiert) ->
            // secondBest=P3 -> Wechsel P2->P3 -> Timer=0. Endlose P2<->P3-Oszillation,
            // Timer wird bei JEDEM Wechsel auf 0 gesetzt -> Safety Timeout feuert NIE
            // -> PERMANENTER Deadlock. Sequential: Entity bleibt stehen, Timer akkumuliert,
            // Safety Timeout greift. Sobald avoidPhase=0 (frei), gilt Priority wieder.
            // V442.96: Aktive Selbstjustierung erzwingt SEQUENTIAL zur Laufzeit (das
            // User-Flag m_UseSequentialPhases bleibt unangetastet — nach Deaktivierung
            // gilt wieder die User-Wahl). Begruendung (Zessons-Testrunde [5], am Code
            // belegt): Im Priority-Modus lebt nur die Top-Priority-Phase ihr Target —
            // jede andere stirbt ~2 Ticks nach dem Minimum (LowPriorityTimer-Pfad),
            // und das Zyklen-Fenster (phaseCount Starts = 1 Umlauf) verliert seine
            // Semantik, wenn Phasen uebersprungen/wiederholt werden. "Dauern
            // proportional verteilen" ist nur in fester Reihenfolge ehrlich.
            // Gleiche Mechanik wie die GW-avoidPhase-Erzwingung darunter.
            // V443.51: GW IMMER Sequential — bei avoid==0 (SYNCED_FREE) koennte eine
            // Kreuzung mit m_UseSequentialPhases=false (Legacy-Save/Paste) Phasen nach
            // Prioritaet waehlen, ueberspringen oder wiederholen → kein Lockstep, Zyklusformel
            // falsch. Die UI setzt das Flag beim Beitritt, aber alte Daten koennen es nicht haben.
            // Die GW-Bedingung subsumiert die alte (avoid>0 && GW)-Bedingung (die nur bei
            // avoid>0 griff — jetzt IMMER fuer GW-Mitglieder).
            // V446.0: "(mode > 0 && !GW) || GW" == "mode > 0 || GW" (Absorption) — bit-identisch, lesbarer;
            // GW-Bedingung ueber die Formel-Quelle IsGreenWaveMember.
            bool useSequential = customTrafficLights.m_UseSequentialPhases
                || customTrafficLights.m_DynamicPhaseMode > 0
                || customTrafficLights.IsGreenWaveMember();
            if (useSequential)
            {
                int phaseCount = customPhaseDataBuffer.Length;
                // V426.86 (C-7): 0 statt 1 — bei 0 Phasen gibt es keine gültige Gruppe. 0 hält die
                // Kreuzung bei currentGroup=0 (alle rot, sicher) statt kurz Gruppe 1 grün zu flashen
                // (return 1 → Ongoing(group=1) → UpdateLaneSignals würde Gruppe-1-Lanes grün setzen).
                if (phaseCount == 0) return 0;
                
                // Simple sequential: next = current + 1 (wrap around)
                byte nextSequential = (byte)((currentGroup % phaseCount) + 1);
                
                // Check if we should avoid this phase (Green Wave holding pattern)
                if (customTrafficLights.m_AvoidSignalGroup > 0 && nextSequential == customTrafficLights.m_AvoidSignalGroup)
                {
                    // V422.30: Stay at current phase — but ONLY if currentGroup is valid!
                    // When currentGroup=0 (initialization/reset), returning 0 causes
                    // UpdateTrafficLightState to enter a None↔Beginning infinite loop (red blinking).
                    // In that case, ignore avoidPhase and allow normal phase entry.
                    if (currentGroup > 0 && currentGroup <= phaseCount)
                    {
                        return currentGroup;
                    }
                    // currentGroup invalid (0 or out of range) — ignore avoid, allow phase entry
                    return nextSequential;
                }
                
                return nextSequential;
            }
            
            // ========================================
            // LEGACY MODE (priority-based selection)
            // ========================================
            // Original behavior: select next phase based on priority and waiting traffic
            byte nextGroup = 0;
            int maxPriority = -1;
            float maxWaiting = -1;
            
            // Track second-best option in case we need to avoid the best one
            byte secondBestGroup = 0;
            int secondMaxPriority = -1;
            float secondMaxWaiting = -1;
            
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                
                // V421.01: Green Wave Check — BEIDE Bedingungen müssen erfüllt sein
                // Nur neutralisieren wenn Kreuzung tatsächlich in einer aktiven Gruppe ist
                bool isGreenWaveActive = customTrafficLights.IsGreenWaveMember(); // V446.0: Formel-Quelle

                // V113: Bei Green Wave die Multiplikatoren neutralisieren
                // User-Einstellungen werden ignoriert damit Sync-Timing vorhersagbar bleibt
                float effectiveLaneOccupiedMultiplier = isGreenWaveActive ? 1.0f : phase.m_LaneOccupiedMultiplier;
                float effectiveIntervalExponent = isGreenWaveActive ? 2.0f : phase.m_IntervalExponent;
                
                float weightedWaiting = ((float)phase.TotalLaneOccupied()) * effectiveLaneOccupiedMultiplier * math.pow((float)phase.m_TurnsSinceLastRun / (float)customPhaseDataBuffer.Length, effectiveIntervalExponent);
                // V447.0 (Audit K3): 0 * Inf = NaN — pow(turns / count, exp) ueberlaeuft float bei grossem Exponent
                // (Legacy-Textfeld bis 9999) oder sehr langem Warten (turns bis 65535, s. Saettigung oben); bei
                // occupied == 0 wird daraus NaN, das in m_WeightedWaiting (serialisiert) und als "NaN"-String ins
                // Panel-JSON liefe. +Inf allein ist korrekt (laengstes Warten gewinnt den Vergleich) und bleibt.
                if (float.IsNaN(weightedWaiting)) weightedWaiting = 0f;
                if (phase.m_Priority > maxPriority)
                {
                    // Current best becomes second best
                    secondBestGroup = nextGroup;
                    secondMaxPriority = maxPriority;
                    secondMaxWaiting = maxWaiting;
                    // New best
                    nextGroup = (byte)(i + 1);
                    maxPriority = phase.m_Priority;
                    maxWaiting = weightedWaiting;
                }
                else if (phase.m_Priority == maxPriority && weightedWaiting > maxWaiting)
                {
                    // Current best becomes second best
                    secondBestGroup = nextGroup;
                    secondMaxPriority = maxPriority;
                    secondMaxWaiting = maxWaiting;
                    // New best
                    nextGroup = (byte)(i + 1);
                    maxWaiting = weightedWaiting;
                }
                else if (phase.m_Priority > secondMaxPriority || 
                         (phase.m_Priority == secondMaxPriority && weightedWaiting > secondMaxWaiting))
                {
                    // Update second best
                    secondBestGroup = (byte)(i + 1);
                    secondMaxPriority = phase.m_Priority;
                    secondMaxWaiting = weightedWaiting;
                }
                phase.m_WeightedWaiting = weightedWaiting;
                customPhaseDataBuffer[i] = phase;
            }

            int linkedPriority = -1;
            byte linkedNextGroup = 0;
            for (int i = currentGroup - 1; i >= 0 && i < customPhaseDataBuffer.Length - 1; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                if ((phase.m_Options & CustomPhaseData.Options.LinkedWithNextPhase) == 0)
                {
                    break;
                }

                CustomPhaseData nextPhase = customPhaseDataBuffer[i + 1];
                if (linkedNextGroup == 0 && nextPhase.m_Priority > 0)
                {
                    linkedNextGroup = (byte)(i + 2);
                }
                linkedPriority = math.max(linkedPriority, nextPhase.m_Priority);
            }
            if (linkedNextGroup > 0 && linkedPriority >= maxPriority)
            {
                linked = true;
                // Check avoid logic for linked group too
                // V442.45: De facto toter Code — s. Kommentar am Haupt-avoidPhase-Block unten.
                if (customTrafficLights.m_AvoidSignalGroup > 0 && linkedNextGroup == customTrafficLights.m_AvoidSignalGroup)
                {
                    // V422.31: Stay at current group — but ONLY if currentGroup is valid!
                    // Returning 0 causes None↔Beginning infinite loop (red blinking).
                    if (currentGroup > 0 && currentGroup <= customPhaseDataBuffer.Length)
                        return currentGroup;
                    return linkedNextGroup; // invalid currentGroup → allow linked phase entry
                }
                return linkedNextGroup;
            }

            for (int i = nextGroup - 2; i >= 0; i--)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                if ((phase.m_Options & CustomPhaseData.Options.LinkedWithNextPhase) == 0)
                {
                    break;
                }
                if (phase.m_Priority > 0)
                {
                    nextGroup = (byte)(i + 1);
                }
            }
            
            // === AVOID SIGNAL GROUP LOGIC ===
            // V442.45: Dieser Block ist de facto TOTER CODE — m_AvoidSignalGroup wird
            // ausschliesslich von SyncGroupSystem gesetzt (immer im GW-Kontext), und bei
            // GW + avoidPhase > 0 erzwingt useSequential den Sequential Mode (s.o.).
            // Bleibt als Sicherheitsnetz fuer hypothetische kuenftige avoidPhase-Nutzer.
            // Historisch: secondBestGroup statt currentGroup verursachte den Priority-Mode-
            // Deadlock (Phasen-Oszillation P2<->P3, Timer nie akkumuliert, V442.45 Fix 1).
            if (customTrafficLights.m_AvoidSignalGroup > 0 && nextGroup == customTrafficLights.m_AvoidSignalGroup)
            {
                if (secondBestGroup > 0 && secondBestGroup != customTrafficLights.m_AvoidSignalGroup)
                {
                    return secondBestGroup;
                }
                // V422.31: Stay at current group — but ONLY if currentGroup is valid!
                // Returning 0 causes None↔Beginning infinite loop (red blinking).
                if (currentGroup > 0 && currentGroup <= customPhaseDataBuffer.Length)
                    return currentGroup;
                return nextGroup; // invalid currentGroup → allow phase entry
            }
            
            return nextGroup;
        }

        private static int MaxPriority(DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            int max = int.MinValue;
            foreach (var phase in customPhaseDataBuffer)
            {
                max = math.max(max, phase.m_Priority);
            }
            return max;
        }

        private static float Max(float4 f)
        {
            return math.max(f.w, math.max(f.x, math.max(f.y, f.z)));
        }
        
        /// <summary>
        /// V182: REAL THROUGHPUT MEASUREMENT
        /// 
        /// Instead of counting waiting vehicles, we count vehicles PASSING THROUGH the intersection.
        /// The subLaneBuffer contains Node-SubLanes = short connecting pieces INSIDE the intersection.
        /// Vehicles on these lanes are actively crossing, not waiting!
        ///
        /// Method: Integral measurement
        /// - Every frame: Accumulate count of vehicles on Node-SubLanes + measure avg lane length
        /// - Every 30 game minutes: Calculate average, convert to VPH, store sample
        ///
        /// V425.04: Adaptive multiplier with actual speed limits (Little's Law):
        /// VPH = avgVehiclesInNode × (3600 / estimatedCrossingTime)
        /// estimatedCrossingTime = avgLaneLength / (avgSpeedLimit × 0.5)
        /// Speed limits read from CarLane.m_SpeedLimit (m/s), confirmed by V425.03 diagnostic.
        /// </summary>
        public static void UpdateFlowHistory(
            PatchedTrafficLightSystem.UpdateTrafficLightsJob job, 
            int unfilteredChunkIndex,
            Entity nodeEntity,
            DynamicBuffer<SubLane> subLaneBuffer)
        {
            // V425.02: Fahrzeugzählung + Lane-Längenmessung in einem Loop
            int vehiclesInNode = 0;
            float totalLaneLength = 0f;
            int laneCount = 0;
            float totalSpeedLimit = 0f;
            int speedLaneCount = 0;
            float totalFlowDistance = 0f; // V426.61: LaneFlow-Speed-Messung
            float totalFlowDuration  = 0f; // V426.61

            foreach (var subLane in subLaneBuffer)
            {
                Entity subLaneEntity = subLane.m_SubLane;

                // V425.04: TryGetComponent statt HasComponent — liest gleichzeitig m_SpeedLimit
                if (!job.m_ExtraTypeHandle.m_CarLane.TryGetComponent(subLaneEntity, out var carLane))
                    continue;

                // Skip master lanes (they're just containers)
                if (job.m_ExtraTypeHandle.m_MasterLane.HasComponent(subLaneEntity))
                    continue;

                // V426.60: Trailer-Filter — Entities mit Controller-Component sind Anhänger
                // (gesteuert von einem anderen Fahrzeug) und dürfen nicht separat gezählt werden.
                // Pattern: identisch mit V426.48 Wartende-Fahrzeuge-Zählung.
                if (job.m_LaneObjects.TryGetBuffer(subLaneEntity, out var laneObjects))
                {
                    foreach (var lo in laneObjects)
                    {
                        if (!job.m_ExtraTypeHandle.m_VehicleController.HasComponent(lo.m_LaneObject))
                            vehiclesInNode++;
                    }
                }

                // V425.02: Measure lane length for adaptive throughput multiplier
                if (job.m_CurveData.TryGetComponent(subLaneEntity, out var curve))
                {
                    totalLaneLength += curve.m_Length;
                    laneCount++;
                }

                // V425.04: Read actual speed limit from CarLane (in m/s, confirmed by V425.03 diagnostic)
                if (carLane.m_SpeedLimit > 0f)
                {
                    totalSpeedLimit += carLane.m_SpeedLimit;
                    speedLaneCount++;
                }

                // V426.61 Fix: LaneFlow INTERPOLIERT lesen (identisch mit CalculateFlow-Pattern!)
                // CalculateFlow schreibt lerp(Distance, Next.y, tf) in History →
                // wir MÜSSEN dieselbe Interpolation anwenden, sonst Delta = raw - interpoliert → negativ → geblockt!
                // V443.50 REVERT: C-3-Direktwrite revertiert, zurueck auf ECB (s. CalculateFlow).
                // Der Anker des VORIGEN Ticks steht dank ECB-Latenz bereit (3.2.1-Verhalten).
                // Reihenfolge: CalculateFlow VOR UpdateFlowHistory (PTLS:166/169, 3.2.1-identisch).
                if (job.m_ExtraTypeHandle.m_LaneFlow.TryGetComponent(subLaneEntity, out var lfFlow) &&
                    job.m_ExtraTypeHandle.m_LaneFlowHistory.TryGetComponent(subLaneEntity, out var lfHistory))
                {
                    float4 tf = job.m_ExtraData.m_TimeFactors * 0.125f;
                    float4 curDist = math.lerp(lfFlow.m_Distance, lfFlow.m_Next.y, tf);
                    float4 curDur  = math.lerp(lfFlow.m_Duration, lfFlow.m_Next.x, tf);
                    float4 dd = math.max(curDist - lfHistory.m_Distance, 0f);
                    float4 dt = math.max(curDur  - lfHistory.m_Duration,  0f);
                    float sumDist = math.csum(dd);
                    float sumDur  = math.csum(dt);
                    if (sumDist > 0f && sumDur > 0f)
                    {
                        totalFlowDistance += sumDist;
                        totalFlowDuration  += sumDur;
                    }
                }
            }

            // V425.04: Adaptive multiplier with ACTUAL speed limits from CarLane (m/s)
            // Little's Law: VPH = avgVehiclesInNode × (3600 / estimatedCrossingTime)
            // estimatedCrossingTime = avgLaneLength / effectiveSpeed
            // effectiveSpeed = actual speed limit × INTERSECTION_SPEED_FACTOR (vehicles brake at intersections)
            const float DEFAULT_LANE_LENGTH = 25f;
            const float DEFAULT_SPEED = 8.33f; // 30 km/h fallback if no speed data available
            const float INTERSECTION_SPEED_FACTOR = 0.5f; // Vehicles travel at ~50% of posted limit through intersections
            const float MIN_CROSSING_TIME = 1f;

            float avgLaneLength = laneCount > 0 ? totalLaneLength / laneCount : DEFAULT_LANE_LENGTH;
            float avgSpeedLimit = speedLaneCount > 0 ? totalSpeedLimit / speedLaneCount : DEFAULT_SPEED / INTERSECTION_SPEED_FACTOR;

            // V426.61: rawSpeed aus LaneFlow-Deltas (Space-Mean-Speed)
            float rawSpeed = (totalFlowDistance > 0f && totalFlowDuration > 0f)
                ? math.clamp(totalFlowDistance / totalFlowDuration, 1f, 50f)
                : 0f;
            if (math.isnan(rawSpeed) || math.isinf(rawSpeed)) rawSpeed = 0f;

            // V426.110 (P3): PersistentTrafficHistory ZUERST lesen — enthält m_SpeedEMA seit Schema 5
            PersistentTrafficHistory history;
            bool hasHistory = job.m_ExtraTypeHandle.m_PersistentTrafficHistory.TryGetComponent(nodeEntity, out history);

            // V426.110 (P3): SpeedEMA aus history (ersetzt separate IntersectionSpeedEMA-Komponente)
            float emaMeasuredSpeed;
            if (hasHistory)
            {
                const float EMA_SPEED_ALPHA = 0.08f;
                float prevEma = history.m_SpeedEMA;
                if (!(prevEma > 0f)) prevEma = rawSpeed > 0f ? rawSpeed : avgSpeedLimit * INTERSECTION_SPEED_FACTOR;
                emaMeasuredSpeed = rawSpeed > 0f
                    ? EMA_SPEED_ALPHA * rawSpeed + (1f - EMA_SPEED_ALPHA) * prevEma
                    : prevEma;
            }
            else
            {
                emaMeasuredSpeed = rawSpeed > 0f ? rawSpeed : avgSpeedLimit * INTERSECTION_SPEED_FACTOR;
            }
            float effectiveSpeed = math.max(emaMeasuredSpeed, 1f);
            float estimatedCrossingTime = math.max(avgLaneLength / effectiveSpeed, MIN_CROSSING_TIME);
            float adaptiveMultiplier = 3600f / estimatedCrossingTime;

            if (!hasHistory)
            {
                history = new PersistentTrafficHistory();
                history.m_LastSampleTime = job.m_ExtraData.m_NormalizedTime;
                history.m_ShortSampleTime = job.m_ExtraData.m_NormalizedTime;
                history.m_VehiclesInNodeEMA = vehiclesInNode;
                history.m_AccumulatedCount = vehiclesInNode;
                history.m_FrameCount = 1;
                history.m_CurrentVPH = vehiclesInNode * adaptiveMultiplier;
                history.m_SpeedEMA = emaMeasuredSpeed; // V426.110 (P3)

                job.m_CommandBuffer.AddComponent(unfilteredChunkIndex, nodeEntity, history);
                return;
            }
            
            // V426.65: Asymmetrischer EMA — "Fast Attack, Slow Release"
            // Steigend (Hauptphase): α=0.2 → Rush sofort sichtbar
            // Fallend (Abbieger, weniger Spuren): α=0.02 → sanfter Rückgang, kein harter Drop
            // Null (Rot/Fußgänger): EMA friert → kein Drop auf 0
            if (vehiclesInNode >= history.m_VehiclesInNodeEMA)
                history.m_VehiclesInNodeEMA = 0.2f * vehiclesInNode + 0.8f * history.m_VehiclesInNodeEMA;
            else if (vehiclesInNode > 0)
                history.m_VehiclesInNodeEMA = 0.02f * vehiclesInNode + 0.98f * history.m_VehiclesInNodeEMA;
            // else: vehiclesInNode = 0 → EMA friert (kein Update)
            
            // V182: Live VPH from EMA
            history.m_CurrentVPH = history.m_VehiclesInNodeEMA * adaptiveMultiplier;
            
            // Sanity bounds
            if (history.m_CurrentVPH < 0) history.m_CurrentVPH = 0;
            // V426: Limit angehoben — große Autobahnkreuze überschreiten 10k VPH
            // V447.0: Formel-Quelle PersistentTrafficHistory.VPH_MAX (auch Lese-Deckel in ApplySanityChecks)
            if (history.m_CurrentVPH > PersistentTrafficHistory.VPH_MAX) history.m_CurrentVPH = PersistentTrafficHistory.VPH_MAX;
            
            // V182: Accumulate for integral measurement
            history.m_AccumulatedCount += vehiclesInNode;
            history.m_FrameCount++;
            
            // V182: Add history sample every 30 game minutes
            if (history.ShouldSample(job.m_ExtraData.m_NormalizedTime))
            {
                // Calculate average vehicles in node over the sample period
                float avgVehiclesInNode = history.m_FrameCount > 0 
                    ? history.m_AccumulatedCount / history.m_FrameCount 
                    : 0;
                
                // Convert to VPH and store
                float sampleVPH = avgVehiclesInNode * adaptiveMultiplier;
                
                // Sanity bounds for sample
                if (sampleVPH < 0) sampleVPH = 0;
                // V426: Limit angehoben (konsistent mit Live-VPH) — V447.0: Formel-Quelle PersistentTrafficHistory.VPH_MAX
                if (sampleVPH > PersistentTrafficHistory.VPH_MAX) sampleVPH = PersistentTrafficHistory.VPH_MAX;
                
                history.AddSample(sampleVPH, job.m_ExtraData.m_NormalizedTime, job.m_ExtraData.m_Frame);
                
                // Reset accumulators for next period
                history.m_AccumulatedCount = 0;
                history.m_FrameCount = 0;
            }
            
            // V426.110 (P3): SpeedEMA in history — single atomic write
            history.m_SpeedEMA = emaMeasuredSpeed;
            job.m_ExtraTypeHandle.m_PersistentTrafficHistory[nodeEntity] = history;
        }
    }
}