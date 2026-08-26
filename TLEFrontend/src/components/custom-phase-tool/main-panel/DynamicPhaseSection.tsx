import { useContext, useMemo, useCallback } from "react";
import styled from "styled-components";

import { bindValue, useValue, call } from "cs2/api";

import { LocaleContext } from "@/context";
import { getString } from "@/localisations";

// V442.71: Kompletter Neubau nach Flow-Rivers/Verkehrsfluss-Konventionen
// (Zessons-Direktive: "unter den Konventionen des Verkehrsfluss Menüs")
// Vorbild: flow-rivers/index.tsx MasterCard + ToggleTile Pattern
// Eckig (kein border-radius), rem-Units, Werder-Gruen-Palette

// =============================================================================
// FARB-KONSTANTEN (aus flow-rivers/index.tsx uebernommen)
// =============================================================================

const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.7)';
const BORDER = 'rgba(255, 255, 255, 0.08)';

// === TYPES ===
interface SyncSettings {
  dynamicPhaseMode: number;
  syncGroupId: number;
  useSyncedCycle: boolean;
}

interface DynamicPhaseSectionProps {
  isCustomPhaseMode: boolean;
}

// =============================================================================
// STYLED COMPONENTS — MasterCard + ToggleTile (Flow-Rivers-Konvention)
// =============================================================================

// V442.71: Feature-Karte mit Toggle (identisch MasterCard in flow-rivers)
const MasterCard = styled.div<{ $active: boolean, $disabled: boolean }>`
  display: flex;
  flex-direction: column;
  padding: 12rem 14rem;
  background: ${p => p.$disabled
    ? 'rgba(0, 0, 0, 0.15)'
    : p.$active ? 'rgba(50, 180, 110, 0.12)' : 'rgba(0, 0, 0, 0.2)'};
  border: 1rem solid ${p => p.$active && !p.$disabled ? 'rgba(50, 180, 110, 0.3)' : BORDER};
  margin-bottom: 10rem;
  cursor: ${p => p.$disabled ? 'not-allowed' : 'pointer'};
  opacity: ${p => p.$disabled ? 0.5 : 1};
`;

const MasterRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
`;

// Slider-Toggle (Flow-Rivers-Masse: Track 44x24, Knob 18, Slide 3->23, ECKIG)
const MasterToggleTrack = styled.div<{ $active: boolean }>`
  width: 44rem;
  height: 24rem;
  position: relative;
  flex-shrink: 0;
  margin-right: 12rem;
  background: ${p => p.$active ? 'rgba(30, 144, 83, 1)' : 'rgba(255, 255, 255, 0.12)'};
`;

const MasterToggleKnob = styled.div<{ $active: boolean }>`
  position: absolute;
  top: 3rem;
  left: ${p => p.$active ? '23rem' : '3rem'};
  width: 18rem;
  height: 18rem;
  background: ${p => p.$active ? 'white' : 'rgba(255, 255, 255, 0.9)'};
`;

const MasterInfo = styled.div`
  flex: 1 1 0%;
  min-width: 0;
`;

const MasterTitle = styled.div<{ $active: boolean }>`
  font-size: 12.5rem;
  font-weight: 600;
  margin-bottom: 3rem;
  color: ${p => p.$active ? 'rgba(120, 230, 170, 1)' : TEXT_PRIMARY};
`;

const MasterDesc = styled.div`
  font-size: 10rem;
  color: ${TEXT_SECONDARY};
  line-height: 1.35;
`;

const MasterBadge = styled.div<{ $active: boolean }>`
  font-size: 9rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  padding: 4rem 8rem;
  margin-left: 12rem;
  flex-shrink: 0;
  color: ${p => p.$active ? 'rgba(120, 230, 170, 1)' : TEXT_SECONDARY};
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.15)' : 'rgba(255, 255, 255, 0.06)'};
`;

// V442.71: Modus-Kacheln (Flow-Rivers ToggleTile-Muster: IconBox + Label + Checkmark)
const ModeTileContainer = styled.div`
  display: flex;
  flex-direction: column;
  margin-bottom: 10rem;
`;

const ModeSectionLabel = styled.div`
  font-size: 10rem;
  font-weight: 600;
  color: ${WERDER_GREEN_LIGHT};
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  padding: 0 2rem;
  margin-bottom: 6rem;
`;

const ModeTile = styled.div<{ $active: boolean }>`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 7rem 10rem;
  margin-bottom: 6rem;
  cursor: pointer;
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.16)' : 'rgba(0, 0, 0, 0.15)'};
  border: 1rem solid ${p => p.$active ? 'rgba(50, 180, 110, 0.45)' : BORDER};
  &:hover {
    background: ${p => p.$active ? 'rgba(50, 180, 110, 0.22)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const TileIconBox = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(0, 0, 0, 0.25);
  margin-right: 10rem;
  flex-shrink: 0;
`;

const TileLabel = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  font-size: 11rem;
  font-weight: 500;
  color: ${p => p.$active ? 'rgba(220, 255, 235, 0.95)' : TEXT_PRIMARY};
`;

const TileDesc = styled.div`
  font-size: 9rem;
  color: ${TEXT_SECONDARY};
  margin-top: 1rem;
`;

const TileCheckmark = () => (
  <svg width="14" height="14" viewBox="0 0 16 16" fill="none">
    <path d="M3 8l3.5 3.5L13 5" stroke="rgba(120, 230, 170, 1)" strokeWidth="2" />
  </svg>
);

// V442.71: Disabled-Hinweis als schlichte Textzeile
const DisabledHint = styled.div`
  font-size: 10rem;
  color: var(--textColorDim);
  padding: 6rem 14rem;
  margin-bottom: 10rem;
`;

// =============================================================================
// SVG ICONS — schlanke Motive, TTE-Designsprache
// =============================================================================

// Grob: breite Stufen (langsame, grobe Anpassung)
const CoarseIcon = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <path d="M2 14h5V10h4V6h5" stroke="rgba(255,255,255,0.7)" strokeWidth="1.5" />
  </svg>
);

// Standard: gleichmaessige Stufen (ausgewogene Anpassung)
const StandardIcon = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <path d="M2 14h3V11h3V8h3V5h3V2h2" stroke="rgba(255,255,255,0.7)" strokeWidth="1.5" />
  </svg>
);

// Praezise: feine Stufen (schnelle, genaue Anpassung)
const PreciseIcon = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <path d="M2 14h2V12.5h2V11h2V9h2V7h2V5h2V3h2V1.5" stroke="rgba(255,255,255,0.7)" strokeWidth="1.5" />
  </svg>
);

// V402.3.1 FE-C1: bindValue() auf Module-Ebene
const mainPanel$ = bindValue<string>("C2VM.TLE", "GetMainPanel", "{}");

// =============================================================================
// COMPONENT
// =============================================================================
export default function DynamicPhaseSection({ isCustomPhaseMode }: DynamicPhaseSectionProps) {
  const locale = useContext(LocaleContext);

  // Get data from backend
  const mainPanelJson = useValue(mainPanel$);

  const syncSettings = useMemo<SyncSettings | null>(() => {
    try {
      const data = JSON.parse(mainPanelJson || "{}");
      return data.syncSettings || null;
    } catch {
      return null;
    }
  }, [mainPanelJson]);

  const dynamicPhaseMode = syncSettings?.dynamicPhaseMode ?? 0;
  const isGreenWaveActive = (syncSettings?.syncGroupId ?? 0) > 0 && (syncSettings?.useSyncedCycle ?? false);
  const isActive = dynamicPhaseMode > 0;
  const isDisabled = !isCustomPhaseMode || isGreenWaveActive;

  // Handlers
  const handleToggle = useCallback(() => {
    if (isDisabled) return;
    const newMode = isActive ? 0 : 2; // Default to Standard when enabling
    call("C2VM.TLE", "CallSetDynamicPhaseMode", JSON.stringify({ mode: newMode }));
  }, [isActive, isDisabled]);

  const handleSetMode = useCallback((mode: number) => {
    if (isDisabled || !isActive) return;
    call("C2VM.TLE", "CallSetDynamicPhaseMode", JSON.stringify({ mode }));
  }, [isActive, isDisabled]);

  // Localized strings
  const title = getString(locale, "DynPhase_Title") || "Self-Adjusting Phases";
  const coarseLabel = getString(locale, "DynPhase_Coarse") || "Coarse";
  const standardLabel = getString(locale, "DynPhase_Standard") || "Standard";
  const preciseLabel = getString(locale, "DynPhase_Precise") || "Precise";
  const activeHint = getString(locale, "DynPhase_ActiveHint") || "Phase durations are automatically adjusted based on traffic conditions.";
  // V442.86: Die *Desc-Keys wurden in V442.85 aus allen Locales entfernt (trugen die
  // alte "Genauigkeits"-Semantik). getString liefert bei fehlendem Key den KEY selbst
  // (truthy!) — das ||-Fallback griff nie, dieses Legacy-Panel haette rohe Key-Strings
  // gezeigt. Jetzt auf die lebenden *Hover-Keys gemappt (Zyklen-Semantik, 15 Sprachen).
  const coarseDesc = getString(locale, "DynPhase_CoarseHover");
  const standardDesc = getString(locale, "DynPhase_StandardHover");
  const preciseDesc = getString(locale, "DynPhase_PreciseHover");
  const disabledGW = getString(locale, "DynPhase_DisabledGW") || "Not available while Green Wave is active.";
  const disabledPattern = getString(locale, "DynPhase_DisabledPattern") || "Only available with custom phases.";

  const onLabel = getString(locale, "DynPhase_On") || "AN";
  const offLabel = getString(locale, "DynPhase_Off") || "AUS";

  // Determine disabled hint text
  const disabledText = !isCustomPhaseMode ? disabledPattern : isGreenWaveActive ? disabledGW : "";

  return (
    <>
      {/* V442.71: MasterCard — Feature-Toggle (Flow-Rivers-Konvention) */}
      <MasterCard $active={isActive} $disabled={isDisabled} onClick={handleToggle}>
        <MasterRow>
          <MasterToggleTrack $active={isActive && !isDisabled}>
            <MasterToggleKnob $active={isActive && !isDisabled} />
          </MasterToggleTrack>
          <MasterInfo>
            <MasterTitle $active={isActive && !isDisabled}>{title}</MasterTitle>
            <MasterDesc>{activeHint}</MasterDesc>
          </MasterInfo>
          <MasterBadge $active={isActive && !isDisabled}>
            {isActive ? onLabel : offLabel}
          </MasterBadge>
        </MasterRow>
      </MasterCard>

      {/* V442.71: Disabled-Hinweis */}
      {isDisabled && disabledText && (
        <DisabledHint>{disabledText}</DisabledHint>
      )}

      {/* V442.71: Modus-Kacheln (nur sichtbar wenn aktiv + nicht disabled) */}
      {isActive && !isDisabled && (
        <ModeTileContainer>
          <ModeSectionLabel>{getString(locale, "DynPhase_ModeLabel") || "ANPASSUNGSMODUS"}</ModeSectionLabel>
          <ModeTile $active={dynamicPhaseMode === 1} onClick={() => handleSetMode(1)}>
            <TileIconBox><CoarseIcon /></TileIconBox>
            <div style={{ flex: '1 1 0%', minWidth: 0 }}>
              <TileLabel $active={dynamicPhaseMode === 1}>{coarseLabel}</TileLabel>
              <TileDesc>{coarseDesc}</TileDesc>
            </div>
            {dynamicPhaseMode === 1 && <TileCheckmark />}
          </ModeTile>
          <ModeTile $active={dynamicPhaseMode === 2} onClick={() => handleSetMode(2)}>
            <TileIconBox><StandardIcon /></TileIconBox>
            <div style={{ flex: '1 1 0%', minWidth: 0 }}>
              <TileLabel $active={dynamicPhaseMode === 2}>{standardLabel}</TileLabel>
              <TileDesc>{standardDesc}</TileDesc>
            </div>
            {dynamicPhaseMode === 2 && <TileCheckmark />}
          </ModeTile>
          <ModeTile $active={dynamicPhaseMode === 3} onClick={() => handleSetMode(3)}>
            <TileIconBox><PreciseIcon /></TileIconBox>
            <div style={{ flex: '1 1 0%', minWidth: 0 }}>
              <TileLabel $active={dynamicPhaseMode === 3}>{preciseLabel}</TileLabel>
              <TileDesc>{preciseDesc}</TileDesc>
            </div>
            {dynamicPhaseMode === 3 && <TileCheckmark />}
          </ModeTile>
        </ModeTileContainer>
      )}
    </>
  );
}
