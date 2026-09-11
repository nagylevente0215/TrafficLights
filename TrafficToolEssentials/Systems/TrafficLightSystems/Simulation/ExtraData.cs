using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation
{
    public struct ExtraData
    {
        public uint m_Frame;

        public float4 m_TimeFactors;

        /// <summary>V141: Normalized game time (0.0-1.0 representing full day) for history sampling</summary>
        public float m_NormalizedTime;

        /// <summary>V443.48: Extra Clear Time — zusaetzliche Ending-Ticks (Gelb+SafeStop) pro Phasenwechsel.
        /// 0 = kein Extra (Basis 2 Ticks = Vanilla, V443.49). Slider 0-5 in Mod-Options.
        /// Gelesen aus Settings.m_ExtraClearTimeTicks (gated auf m_ExtraClearTimeEnabled).
        /// Konsumenten: PatchedTrafficLightSystem (Vanilla-Pfad, Ending-Timer), CustomStateMachine (Custom-Pfad, Ending-Timer).
        /// DynPhase-kompatibel (misst customTrafficLights.m_Timer in Ongoing, nicht trafficLights.m_Timer in Ending).
        /// V443.55: ECT wirkt jetzt AUCH bei GW-Kreuzungen (GW-bypass entfernt, Vanilla-Ending-Basis).
        /// Deterministik erhalten (ECT global, IsOngoingInPhase/Bucket-Sync dauer-unabhaengig).</summary>
        public int m_ExtraClearTicks;

        public ExtraData(PatchedTrafficLightSystem system)
        {
            float normalizedTime = system.m_TimeSystem.normalizedTime;
            float num = normalizedTime * 4f;
            float4 x = new float4(math.max(num - 3f, 1f - num), 1f - math.abs(num - new float3(1f, 2f, 3f)));
            x = math.saturate(x);
            m_TimeFactors = x;
            m_Frame = system.m_SimulationSystem.frameIndex;
            m_NormalizedTime = normalizedTime; // V141: Store for history sampling

            // V443.48: Extra Clear Time aus Settings — Main-Thread-safe (vor Job-Schedule),
            // Clamp als Defense-in-Depth gegen korrupte .coc-Werte.
            var s = Mod.m_Settings;
            m_ExtraClearTicks = (s != null && s.m_ExtraClearTimeEnabled)
                ? System.Math.Clamp(s.m_ExtraClearTimeTicks, 0, 5)
                : 0;
        }
    }
}