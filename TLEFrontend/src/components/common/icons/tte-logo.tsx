import { SVGProps } from "react";

export default function TTELogo(props: SVGProps<SVGSVGElement>) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100" width="100%" height="100%" {...props}>
      {/* Perspektivische Strasse */}
      <line x1="18" y1="95" x2="42" y2="28" stroke="rgba(255, 255, 255, 0.9)" strokeWidth="3" strokeLinecap="round"/>
      <line x1="82" y1="95" x2="58" y2="28" stroke="rgba(255, 255, 255, 0.9)" strokeWidth="3" strokeLinecap="round"/>

      {/* Gestrichelte Mittellinie */}
      <line x1="50" y1="92" x2="50" y2="76" stroke="rgba(255, 255, 255, 0.9)" strokeWidth="2.5" strokeLinecap="round"/>
      <line x1="50" y1="68" x2="50" y2="54" stroke="rgba(255, 255, 255, 0.9)" strokeWidth="2.5" strokeLinecap="round"/>

      {/* T-Form: Horizontaler Balken */}
      <rect x="28" y="5" width="44" height="8" rx="4" fill="rgba(255, 255, 255, 0.9)"/>

      {/* Ampel-Mast */}
      <rect x="44" y="11" width="12" height="38" rx="3" fill="rgba(255, 255, 255, 0.9)"/>

      {/* Ampel-Lichter */}
      <circle cx="50" cy="19" r="4" fill="#EF4444"/>
      <circle cx="50" cy="30" r="4" fill="#F59E0B"/>
      <circle cx="50" cy="41" r="4" fill="#22C55E"/>
    </svg>
  );
}
