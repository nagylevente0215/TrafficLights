// V443.23: TTE-eigenes Fahrrad-Icon (stroke-basiert, aus IvBicycleIcon-Vorlage).
// Ersetzt MDI bicycle (fill-path).
import { SVGProps } from "react";

export default function Bicycle(props: SVGProps<SVGSVGElement>) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 18 18" fill="none"
      stroke="rgba(255, 255, 255, 0.9)" strokeWidth="1.3" strokeLinecap="round" strokeLinejoin="round" {...props}>
      {/* Raeder */}
      <circle cx="4.8" cy="11.9" r="3" />
      <circle cx="13.2" cy="11.9" r="3" />
      {/* Rahmen (Doppeldreieck) */}
      <path d="M4.8 11.9 L7.7 6.5 L11.9 6.5 L9.1 11.9 Z" />
      {/* Hintere Gabel */}
      <path d="M11.9 6.5 L13.2 11.9" />
      {/* Lenker */}
      <path d="M11.9 6.5 L12.3 4.7 M11.2 4.7 L13.4 4.7" strokeWidth="1.2" />
      {/* Sattel */}
      <path d="M7.7 6.5 L7.4 5.2 M6.5 5.2 L8.5 5.2" strokeWidth="1.2" />
    </svg>
  );
}
