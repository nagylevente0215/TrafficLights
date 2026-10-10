import { ModRegistrar } from "cs2/modding";
import { bindValue, useValue } from 'cs2/api';
import engine from 'cohtml/cohtml';

import App from './app';

// V443.18: Panel-Transparenz (0 = opak, 100 = durchsichtig)
const panelTransparency$ = bindValue<number>("C2VM.TLE", "tle.panelTransparency", 0);
// V445.3: Button-Position (0 = Toolbar, 1 = UniversalModMenu)
export const buttonPosition$ = bindValue<number>("C2VM.TLE", "tle.buttonPosition", 0);

// V445.3: Vanilla Floating-Button CSS-Klassen (fuer BetterButtons-Kompatibilitaet).
// REF-OBJEKT statt Primitive (webpack Import-Snapshot-Bug).
export const floatingBtnRef = { className: null as string | null };

// V443.18/V445.3: TTE-Root — rendert App IMMER (Panels muessen an GameTopLeft bleiben).
// Der FloatingButton INNERHALB von App versteckt sich im UMM-Modus (showFloatingButton).
const TteRoot = () => {
  const transparency = useValue(panelTransparency$);
  const alpha = 1 - transparency / 100;
  const panelBg = `rgba(42, 55, 83, ${alpha.toFixed(3)})`;
  const panelBlur = (alpha >= 1 || alpha <= 0) ? 'none' : 'blur(16px)';
  return (
    <div id="c2vm-tle" style={{
      margin: 0,
      '--ttePanelBg': panelBg,
      '--ttePanelBlur': panelBlur,
    } as React.CSSProperties}>
      <App />
    </div>
  );
};

// V445.3c: UMM-Eintrag — nutzt die Vanilla floating-icon-button Klasse (wie andere Mods im UMM).
// Ohne die Vanilla-Klasse passt das Icon nicht ins UMM-Grid (falsche Groesse/Position).
// Klick oeffnet das TTE-Hauptmenue (FunctionSelection).
const ummIconStyle = { width: '100%', height: '100%' } as const;
// Fallback-Style wenn die Vanilla-Klasse nicht verfuegbar ist (aeltere Spielversionen)
const ummFallbackStyle = {
  display: 'flex', justifyContent: 'center', alignItems: 'center',
  width: 'var(--floatingToggleSize)', height: 'var(--floatingToggleSize)',
  padding: 'var(--gap2)', background: 'var(--panelColorNormal)',
  cursor: 'pointer',
} as const;
const TteUmmEntry = () => {
  const btnPos = useValue(buttonPosition$);
  if (btnPos !== 1) return null;
  const cls = floatingBtnRef.className;
  return (
    <div className={cls || undefined} style={cls ? undefined : ummFallbackStyle}
      onClick={() => engine.call("C2VM.TLE.CallSetMainPanelState", JSON.stringify({ value: "1" }))}>
      <img src="coui://ui-mods/images/C2VM-TTE-Icon.svg" style={ummIconStyle} />
    </div>
  );
};

const register: ModRegistrar = (moduleRegistry) => {
  // V445.3: BetterButtons-Kompatibilitaet — Vanilla Floating-Button CSS-Klasse extrahieren
  try {
    const floatingBtnModule = moduleRegistry.registry.get(
      "game-ui/common/input/button/floating-icon-button.module.scss"
    );
    floatingBtnRef.className = floatingBtnModule?.classes?.button ?? null;
  } catch { /* defensiv */ }

  // V445.3: App IMMER bei GameTopLeft (Panels oeffnen dort). UMM bekommt NUR einen Trigger-Button.
  moduleRegistry.append("GameTopLeft", () => <TteRoot />);
  moduleRegistry.append("UniversalModMenu", () => <TteUmmEntry />);
};

export default register;