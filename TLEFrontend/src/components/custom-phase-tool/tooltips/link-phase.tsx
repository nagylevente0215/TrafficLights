// V420.45: Diese Komponente wird nicht mehr direkt verwendet.
// Der Tooltip ist jetzt inline in item-divider.tsx mit erweiterter Funktionalität.
// Diese Datei bleibt für eventuelle andere Verwendungen.

import { useContext } from "react";

import { LocaleContext } from "@/context";
import { getString } from "@/localisations";

import TooltipContainer from "@/components/common/tooltip-container";

export default function LinkPhase(props: {link: boolean}) {
  const locale = useContext(LocaleContext);
  return (
    <TooltipContainer>
      {props.link && (getString(locale, "LinkPhase") || "Link Phase")}
      {!props.link && (getString(locale, "UnlinkPhase") || "Unlink Phase")}
    </TooltipContainer>
  );
}
