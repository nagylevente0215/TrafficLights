// V443.23: TTE-eigenes Tram/Schienen-Icon (Fable 5.1 Frontal, stroke-basiert).
// Ersetzt MDI train (fill-path). Wird im Kreuzungs-Overlay fuer trackLane verwendet.
// Alle rects mit rx durch path+Q ersetzt (Cohtml).
import { SVGProps } from "react";

export default function Train(props: SVGProps<SVGSVGElement>) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 64 64" fill="none"
      stroke="rgba(255, 255, 255, 0.9)" strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" {...props}>
      <path d="M20 14 Q22 9 27 9 H37 Q42 9 44 14" />
      <path d="M28 9 H36 L35 18 H29 Z" />
      <path d="M24 18 L40 18 Q49 18 49 27 L49 45 Q49 54 40 54 L24 54 Q15 54 15 45 L15 27 Q15 18 24 18 Z" />
      <path d="M25 25 L39 25 Q42 25 42 28 L42 35 Q42 38 39 38 L25 38 Q22 38 22 35 L22 28 Q22 25 25 25 Z" />
      <circle cx="23" cy="46" r="2" fill="rgba(255, 255, 255, 0.9)" stroke="none" />
      <circle cx="41" cy="46" r="2" fill="rgba(255, 255, 255, 0.9)" stroke="none" />
      <path d="M22 54 L18 61" />
      <path d="M42 54 L46 61" />
    </svg>
  );
}
