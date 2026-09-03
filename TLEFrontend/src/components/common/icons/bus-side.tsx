// V443.23: TTE-eigenes Bus-Icon (Fable 5.1 Frontal, stroke-basiert).
// Ersetzt MDI bus-side (fill-path). Alle rects mit rx durch path+Q ersetzt (Cohtml).
// Gleiche Props-Signatur fuer Rueckwaertskompatibilitaet.
import { SVGProps } from "react";

export default function BusSide(props: SVGProps<SVGSVGElement>) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 64 64" fill="none"
      stroke="rgba(255, 255, 255, 0.9)" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" {...props}>
      <path d="M21 6 L43 6 Q52 6 52 15 L52 41 Q52 50 43 50 L21 50 Q12 50 12 41 L12 15 Q12 6 21 6 Z" />
      <path d="M26 12 H38" />
      <path d="M22 17 L42 17 Q45 17 45 20 L45 29 Q45 32 42 32 L22 32 Q19 32 19 29 L19 20 Q19 17 22 17 Z" />
      <circle cx="21" cy="41" r="2" fill="rgba(255, 255, 255, 0.9)" stroke="none" />
      <circle cx="43" cy="41" r="2" fill="rgba(255, 255, 255, 0.9)" stroke="none" />
      <path d="M12 21 a4 4 0 0 0 0 8" />
      <path d="M52 21 a4 4 0 0 1 0 8" />
      <path d="M16 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
      <path d="M39 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
    </svg>
  );
}
