// V443.23: TTE-eigenes Auto-Icon (Seitenansicht, stroke-basiert).
// Ersetzt MDI car (fill-path). Gleiche Props-Signatur fuer Rueckwaertskompatibilitaet.
import { SVGProps } from "react";

export default function Car(props: SVGProps<SVGSVGElement>) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 18 18" fill="none"
      stroke="rgba(255, 255, 255, 0.9)" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" {...props}>
      <path d="M2.2 12.4 L2.2 10.6 C2.2 9.9 2.7 9.3 3.4 9.2 L5.6 8.9 L7.3 6.7 C7.6 6.3 8.1 6.1 8.6 6.1 L11 6.1 C11.5 6.1 12 6.3 12.3 6.7 L14 8.9 L15 9.2 C15.5 9.4 15.8 9.8 15.8 10.3 L15.8 12.4" />
      <circle cx="5.3" cy="12.4" r="1.6" strokeWidth="1.3" />
      <circle cx="12.7" cy="12.4" r="1.6" strokeWidth="1.3" />
      <path d="M6.9 12.4 L11.1 12.4" strokeWidth="1.3" />
    </svg>
  );
}
