import { ModRegistrar } from "cs2/modding";
import { bindValue, useValue } from 'cs2/api';

import App from './app';

// V443.18: Panel-Transparenz (0 = opak, 100 = durchsichtig)
const panelTransparency$ = bindValue<number>("C2VM.TLE", "tle.panelTransparency", 0);

// V443.18: TTE-Root mit eigenen CSS-Variablen fuer Panel-Transparenz
// Setzt --ttePanelBg und --ttePanelBlur am Root-DIV (ab erstem Frame, kein useEffect noetig).
// Farbe rgb(42,55,83) = Vanilla Default-Theme-Panel-Basis (Decomp-belegt).
const TteRoot = () => {
  const transparency = useValue(panelTransparency$);
  const alpha = 1 - transparency / 100;
  const panelBg = `rgba(42, 55, 83, ${alpha.toFixed(3)})`;
  // V443.18-Fix (Fable F1+F4): blur(16px) statt blur(16rem) — rem in blur()
  // hat keinen Praezedenzfall im aktiven Code (Cohtml-Kompatibilitaet unbelegt).
  // Bei alpha=0 (100% transparent) UND alpha=1 (0% transparent): blur=none.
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

const register: ModRegistrar = (moduleRegistry) => {
  moduleRegistry.append("GameTopLeft", () => <TteRoot />);
};

export default register;