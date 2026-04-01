/**
 * V420.57a: Eckiges Info-Icon (TTE Konvention)
 * Quadrat ohne border-radius, wie checkbox-marked.tsx
 */

import { SVGProps } from "react";

export default function Info(props: SVGProps<SVGSVGElement>) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 24 24" {...props}>
      {/* Eckiger Rahmen (wie Checkbox) */}
      <path fill="rgba(255, 255, 255, 0.9)" d="M19,3H5C3.89,3 3,3.89 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5C21,3.89 20.1,3 19,3M19,5V19H5V5H19Z" />
      {/* Info "i" Symbol */}
      <circle cx="12" cy="8" r="1.2" fill="rgba(255, 255, 255, 0.9)" />
      <rect x="11" y="10.5" width="2" height="5.5" fill="rgba(255, 255, 255, 0.9)" />
    </svg>
  );
}
