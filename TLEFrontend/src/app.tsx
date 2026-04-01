import { useEffect, useMemo, useState } from "react";

import engine from "cohtml/cohtml";
import { bindValue, useValue } from "cs2/api";

import { CityConfigurationContext, defaultCityConfiguration, LocaleContext } from "./context";
import { TooltipProvider } from "./tooltip-context";
import { defaultLocale } from "./localisations";

import MainPanel from "./components/main-panel";
import CustomPhaseTool from "./components/custom-phase-tool";

// V396 M4: Module-level bindings (called once, not per render)
const locale$ = bindValue<string>("C2VM.TLE", "GetLocale", "{}");
const cityConfig$ = bindValue<string>("C2VM.TLE", "GetCityConfiguration", JSON.stringify(defaultCityConfiguration));

export default function App() {
  const [locale, setLocale] = useState(defaultLocale);

  const localeValue = useValue(locale$);
  // V396 M5: Memoize JSON.parse to avoid parsing on every render
  const newLocale = useMemo(() => {
    try { return JSON.parse(localeValue || '{}'); }
    catch { return {}; }
  }, [localeValue]);

  if (newLocale.locale && newLocale.locale != locale) {
    setLocale(newLocale.locale);
  }

  const cityConfigurationJson = useValue(cityConfig$);
  const cityConfiguration = useMemo(() => {
    try { return JSON.parse(cityConfigurationJson || '{}'); }
    catch { return defaultCityConfiguration; }
  }, [cityConfigurationJson]);

  useEffect(() => {
    const keyDownHandler = (event: KeyboardEvent) => {
      if (event.ctrlKey && event.key == "S") {
        engine.call("C2VM.TLE.CallKeyPress", JSON.stringify({ctrlKey: event.ctrlKey, key: event.key}));
      }
    };
    document.addEventListener("keydown", keyDownHandler);
    return () => document.removeEventListener("keydown", keyDownHandler);
  }, []);

  return (
    <TooltipProvider>
      <CityConfigurationContext.Provider value={cityConfiguration}>
        <LocaleContext.Provider value={locale}>
          <MainPanel />
          <CustomPhaseTool />
        </LocaleContext.Provider>
      </CityConfigurationContext.Provider>
    </TooltipProvider>
  );
}