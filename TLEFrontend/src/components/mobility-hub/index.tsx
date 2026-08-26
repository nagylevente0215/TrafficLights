/**
 * MobilityHubPanel.tsx - V376
 *
 * V376 Zone Drawing Fix + 3-Tab Panel:
 * - 3 Tabs: Dashboard | Zones | Templates
 * - TabBar OUTSIDE ContentArea (only content scrolls)
 * - Width: 420rem
 * - Dashboard: StatsRow with 3 StatBoxes, readonly DashboardZoneCards
 * - Zones: Drawing overlay OR zone list with full rule editor
 * - Templates: Placeholder for V379
 * - Through-traffic uses [-10] [value%] [+10] buttons
 * - Vehicle filter uses green/red VehicleChip pattern
 * - Speed steps include 120
 * - Panel open/close uses boolean true/false
 *
 * CS2-UI Regeln: kein calc(), rem-Einheiten, keine Emojis,
 * styled-components, trigger() + bindValue()/useValue()
 */

import { useContext, useCallback, useEffect, useState, useMemo } from 'react';
import styled from 'styled-components';
import { bindValue, useValue, trigger } from 'cs2/api';
import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import Car from '@/components/common/icons/car';
import Bus from '@/components/common/icons/bus';
import ChevronDown from '@/components/common/icons/chevron-down';

// V380: TCZ FROZEN - This panel is disabled until TCZ_ENABLED
const TCZ_ENABLED = false;

// =============================================================================
// COLORS
// =============================================================================

const TCZ_ORANGE = "rgba(245, 158, 11, 1)";
const TCZ_ORANGE_LIGHT = "rgba(251, 191, 36, 1)";
const TCZ_ORANGE_DARK = "rgba(217, 119, 6, 1)";
const TCZ_GLOW = "0 0 15rem rgba(245, 158, 11, 0.5)";
const SUCCESS_GREEN = "rgba(34, 197, 94, 1)";
const WARNING_ORANGE = "rgba(245, 158, 11, 1)";
const DANGER_RED = "rgba(239, 68, 68, 1)";
const RULE_ALLOWED = "rgba(34, 197, 94, 1)";
const RULE_FORBIDDEN = "rgba(239, 68, 68, 1)";
const RULE_LEZ = "rgba(34, 197, 94, 1)";

// =============================================================================
// STYLED COMPONENTS - MAIN LAYOUT
// =============================================================================

const PanelContainer = styled.div`
  width: 420rem;
  min-width: 380rem;
  max-width: 460rem;
  background-color: var(--panelColorNormal);
  backdrop-filter: var(--panelBlur);
  color: var(--textColor);
  display: flex;
  flex-direction: column;
  position: relative;
  border-left: 4rem solid ${TCZ_ORANGE};
`;

const PanelHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  background: linear-gradient(135deg, ${TCZ_ORANGE} 0%, ${TCZ_ORANGE_DARK} 100%);
  padding: 14rem 20rem;
  box-shadow: ${TCZ_GLOW};
`;

const PanelTitle = styled.div`
  font-size: 1.2em;
  font-weight: bold;
  color: white;
  text-shadow: 0 2rem 4rem rgba(0, 0, 0, 0.3);
  display: flex;
  align-items: center;
  gap: 10rem;
`;

const TitleIcon = styled.span`
  font-size: 1.1em;
`;

const CloseButton = styled.div`
  width: 32rem;
  height: 32rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(255, 255, 255, 0.2);
  border-radius: 6rem;
  cursor: pointer;
  color: white;
  font-size: 1.2em;
  font-weight: bold;
  transition: all 0.2s;

  &:hover {
    background: rgba(255, 255, 255, 0.3);
  }
`;

// =============================================================================
// TAB BAR (outside ContentArea)
// =============================================================================

const TabBar = styled.div`
  display: flex;
  border-bottom: 1rem solid rgba(255, 255, 255, 0.1);
  background: rgba(0, 0, 0, 0.15);
`;

const TabButton = styled.div<{ $active?: boolean }>`
  flex: 1;
  padding: 10rem 0;
  text-align: center;
  font-size: 12rem;
  font-weight: ${props => props.$active ? '600' : '400'};
  color: ${props => props.$active ? TCZ_ORANGE_LIGHT : 'var(--textColorDim)'};
  border-bottom: 2rem solid ${props => props.$active ? TCZ_ORANGE : 'transparent'};
  cursor: pointer;
  transition: all 0.15s;

  &:hover {
    color: ${props => props.$active ? TCZ_ORANGE_LIGHT : 'var(--textColor)'};
    background: rgba(255, 255, 255, 0.03);
  }
`;

// =============================================================================
// CONTENT AREA (scrollable)
// =============================================================================

const ContentArea = styled.div`
  padding: 16rem;
  display: flex;
  flex-direction: column;
  gap: 12rem;
  max-height: 700rem;
  overflow-y: auto;
`;

// =============================================================================
// DRAWING OVERLAY
// =============================================================================

const DrawingOverlay = styled.div`
  background: rgba(245, 158, 11, 0.15);
  border: 1rem solid rgba(245, 158, 11, 0.4);
  border-radius: 8rem;
  padding: 14rem;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12rem;
`;

// V442.31-Fix (gleiche Klasse wie Depot-Zones-Zeichenmodus): mehrere JSX-Text-Nodes im
// Cohtml-Default-Column-Flex = eine Zeile je Node -> EIN Text-Node + explizite Row.
const DrawingText = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  font-size: 13rem;
  font-weight: 600;
  color: ${TCZ_ORANGE_LIGHT};
`;

// =============================================================================
// BUTTONS
// =============================================================================

const Button = styled.button<{ $variant?: 'primary' | 'success' | 'danger' | 'ghost' }>`
  padding: 10rem 16rem;
  border: none;
  border-radius: 6rem;
  font-size: 12rem;
  font-weight: 500;
  cursor: pointer;
  transition: all 0.15s;
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 8rem;

  ${props => {
    switch (props.$variant) {
      case 'success':
        return `
          background: linear-gradient(135deg, ${SUCCESS_GREEN} 0%, rgba(22, 163, 74, 1) 100%);
          color: white;
          &:hover {
            background: linear-gradient(135deg, rgba(74, 222, 128, 1) 0%, ${SUCCESS_GREEN} 100%);
          }
        `;
      case 'danger':
        return `
          background: linear-gradient(135deg, ${DANGER_RED} 0%, rgba(220, 38, 38, 1) 100%);
          color: white;
          &:hover {
            background: linear-gradient(135deg, rgba(252, 129, 129, 1) 0%, ${DANGER_RED} 100%);
          }
        `;
      case 'ghost':
        return `
          background: transparent;
          color: var(--textColorDim);
          border: 1rem solid rgba(255, 255, 255, 0.15);
          &:hover {
            background: rgba(255, 255, 255, 0.05);
            color: var(--textColor);
          }
        `;
      default: // primary - TCZ Orange
        return `
          background: linear-gradient(135deg, ${TCZ_ORANGE} 0%, ${TCZ_ORANGE_DARK} 100%);
          color: white;
          box-shadow: ${TCZ_GLOW};
          &:hover {
            background: linear-gradient(135deg, ${TCZ_ORANGE_LIGHT} 0%, ${TCZ_ORANGE} 100%);
          }
        `;
    }
  }}
`;

// =============================================================================
// DASHBOARD TAB
// =============================================================================

const StatsRow = styled.div`
  display: flex;
  gap: 8rem;
`;

const StatBox = styled.div`
  flex: 1;
  background: rgba(0, 0, 0, 0.25);
  border-radius: 8rem;
  padding: 12rem;
  text-align: center;
`;

const StatValue = styled.div`
  font-size: 20rem;
  font-weight: 700;
  color: ${TCZ_ORANGE_LIGHT};
`;

const StatLabel = styled.div`
  font-size: 10rem;
  color: var(--textColorDim);
  margin-top: 4rem;
`;

const DashboardZoneCard = styled.div<{ $color?: string }>`
  background: rgba(0, 0, 0, 0.2);
  border-radius: 6rem;
  border-left: 3rem solid ${props => props.$color || TCZ_ORANGE};
  padding: 10rem 12rem;
  display: flex;
  align-items: center;
  gap: 8rem;
`;

const DashboardZoneName = styled.div`
  flex: 1;
  font-size: 12rem;
  font-weight: 600;
  color: var(--textColor);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  min-width: 0;
`;

const DashboardZoneSummary = styled.div`
  font-size: 10rem;
  color: var(--textColorDim);
  white-space: nowrap;
  flex-shrink: 0;
`;

const DashboardZoneStatus = styled.div<{ $active?: boolean }>`
  font-size: 9rem;
  padding: 2rem 6rem;
  border-radius: 3rem;
  background: ${props => props.$active ? 'rgba(34, 197, 94, 0.15)' : 'rgba(239, 68, 68, 0.15)'};
  color: ${props => props.$active ? SUCCESS_GREEN : DANGER_RED};
  flex-shrink: 0;
`;

// =============================================================================
// ZONE CARD (Zones Tab)
// =============================================================================

const ZoneListContainer = styled.div`
  display: flex;
  flex-direction: column;
  gap: 8rem;
`;

const ZoneCard = styled.div<{ $color?: string; $inactive?: boolean }>`
  background: rgba(0, 0, 0, 0.25);
  border-radius: 8rem;
  border-left: 3rem solid ${props => props.$color || TCZ_ORANGE};
  overflow: hidden;
  opacity: ${props => props.$inactive ? '0.5' : '1'};
`;

const ZoneCardHeader = styled.div`
  display: flex;
  align-items: center;
  gap: 8rem;
  padding: 10rem 12rem;
  cursor: pointer;

  &:hover {
    background: rgba(255, 255, 255, 0.03);
  }
`;

const ZoneColorIndicator = styled.div`
  width: 14rem;
  height: 14rem;
  border-radius: 3rem;
  flex-shrink: 0;
`;

const ZoneName = styled.div`
  flex: 1;
  font-size: 13rem;
  font-weight: 600;
  color: var(--textColor);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  min-width: 0;
  cursor: text;

  &:hover {
    color: ${TCZ_ORANGE_LIGHT};
  }
`;

const ZoneNameInput = styled.input`
  flex: 1;
  font-size: 13rem;
  font-weight: 600;
  color: var(--textColor);
  background: rgba(0, 0, 0, 0.3);
  border: 1rem solid ${TCZ_ORANGE};
  border-radius: 4rem;
  padding: 2rem 6rem;
  min-width: 0;
  outline: none;

  &:focus {
    border-color: ${TCZ_ORANGE_LIGHT};
  }
`;

const ZoneSummary = styled.div`
  font-size: 10rem;
  color: var(--textColorDim);
  white-space: nowrap;
  flex-shrink: 0;
`;

const ZoneDeleteButton = styled.button`
  width: 24rem;
  height: 24rem;
  border: none;
  border-radius: 4rem;
  background: rgba(255, 255, 255, 0.08);
  color: var(--textColor);
  font-size: 12rem;
  cursor: pointer;
  display: flex;
  align-items: center;
  justify-content: center;
  transition: background 0.15s ease;
  flex-shrink: 0;

  &:hover {
    background: rgba(239, 68, 68, 0.4);
  }
`;

const PresetBadge = styled.span`
  font-size: 9rem;
  padding: 1rem 6rem;
  border-radius: 3rem;
  background: rgba(245, 158, 11, 0.15);
  color: ${TCZ_ORANGE_LIGHT};
  white-space: nowrap;
  flex-shrink: 0;
`;

const ExpandIndicator = styled.div<{ $expanded: boolean }>`
  width: 16rem;
  height: 16rem;
  flex-shrink: 0;
  color: var(--textColorDim);
  transform: rotate(${props => props.$expanded ? '180deg' : '0deg'});
`;

const VehicleIcon = styled.div`
  width: 14rem;
  height: 14rem;
  flex-shrink: 0;
`;

const RuleDivider = styled.div`
  height: 1rem;
  background: rgba(255, 255, 255, 0.06);
  margin: 10rem 0 2rem 0;
`;

// =============================================================================
// ZONE DETAILS (EXPANDED)
// =============================================================================

const ZoneDetails = styled.div<{ $expanded: boolean }>`
  display: ${props => props.$expanded ? 'block' : 'none'};
  padding: 10rem 12rem 12rem 12rem;
  border-top: 1rem solid rgba(255, 255, 255, 0.06);
`;

// =============================================================================
// RULE SECTIONS
// =============================================================================

const RuleSection = styled.div`
  margin-top: 8rem;
`;

const RuleSectionHeader = styled.div`
  font-size: 0.85em;
  color: var(--textColorDim);
  margin-bottom: 6rem;
  font-weight: bold;
`;

// =============================================================================
// PRESET BUTTONS
// =============================================================================

const PresetRow = styled.div`
  display: flex;
  flex-wrap: wrap;
  gap: 4rem;
`;

const PresetButton = styled.button<{ $active?: boolean }>`
  padding: 4rem 8rem;
  border-radius: 4rem;
  border: 1rem solid ${props => props.$active ? TCZ_ORANGE : 'var(--textColorDimmer)'};
  background: ${props => props.$active ? 'rgba(245, 158, 11, 0.2)' : 'transparent'};
  color: ${props => props.$active ? TCZ_ORANGE : 'var(--textColor)'};
  font-size: 0.75em;
  cursor: pointer;
`;

// =============================================================================
// SPEED BUTTONS
// =============================================================================

const SpeedButtonRow = styled.div`
  display: flex;
  flex-wrap: wrap;
  gap: 4rem;
`;

const SpeedButton = styled.button<{ $active?: boolean }>`
  padding: 4rem 8rem;
  border-radius: 4rem;
  border: 1rem solid ${props => props.$active ? TCZ_ORANGE : 'var(--textColorDimmer)'};
  background: ${props => props.$active ? TCZ_ORANGE : 'transparent'};
  color: ${props => props.$active ? '#fff' : 'var(--textColor)'};
  font-size: 0.8em;
  cursor: pointer;
  min-width: 36rem;
  text-align: center;
`;

// =============================================================================
// THROUGH-TRAFFIC: [-10] [value%] [+10] pattern
// =============================================================================

const ThroughTrafficRow = styled.div`
  display: flex;
  align-items: center;
  gap: 6rem;
  margin-top: 4rem;
`;

const ThroughTrafficButton = styled.button`
  padding: 4rem 10rem;
  border-radius: 4rem;
  border: 1rem solid ${WARNING_ORANGE};
  background: rgba(245, 158, 11, 0.15);
  color: ${WARNING_ORANGE};
  font-size: 0.8em;
  cursor: pointer;
  font-weight: 600;

  &:hover {
    background: rgba(245, 158, 11, 0.3);
  }
`;

const ThroughTrafficValue = styled.div`
  padding: 4rem 12rem;
  border-radius: 4rem;
  background: rgba(245, 158, 11, 0.25);
  color: ${TCZ_ORANGE_LIGHT};
  font-size: 0.85em;
  font-weight: 700;
  min-width: 48rem;
  text-align: center;
`;

// =============================================================================
// VEHICLE FILTER: Green/Red Chips
// =============================================================================

const VehicleChipRow = styled.div`
  display: flex;
  flex-wrap: wrap;
  gap: 6rem;
`;

const VehicleChip = styled.div<{ $restricted?: boolean }>`
  display: flex;
  align-items: center;
  gap: 4rem;
  padding: 4rem 8rem;
  border-radius: 4rem;
  border: 1rem solid ${props => props.$restricted ? RULE_FORBIDDEN : RULE_ALLOWED};
  background: ${props => props.$restricted ? 'rgba(239, 68, 68, 0.15)' : 'rgba(34, 197, 94, 0.15)'};
  color: var(--textColor);
  font-size: 0.8em;
  cursor: pointer;
`;

const ChipStatus = styled.span<{ $restricted?: boolean }>`
  font-size: 0.85em;
  font-weight: 600;
  color: ${props => props.$restricted ? RULE_FORBIDDEN : RULE_ALLOWED};
`;

// =============================================================================
// LEZ CHIP (special - green for eco)
// =============================================================================

const LEZChip = styled.div<{ $active?: boolean }>`
  display: flex;
  align-items: center;
  gap: 4rem;
  padding: 4rem 8rem;
  border-radius: 4rem;
  border: 1rem solid ${props => props.$active ? RULE_LEZ : 'var(--textColorDimmer)'};
  background: ${props => props.$active ? 'rgba(34, 197, 94, 0.15)' : 'transparent'};
  color: var(--textColor);
  font-size: 0.8em;
  cursor: pointer;
  margin-top: 4rem;
`;

const LEZStatus = styled.span<{ $active?: boolean }>`
  font-size: 0.85em;
  font-weight: 600;
  color: ${props => props.$active ? RULE_LEZ : 'var(--textColorDimmer)'};
`;

// =============================================================================
// RULE TOGGLE
// =============================================================================

const RuleToggle = styled.div<{ $active?: boolean }>`
  display: flex;
  align-items: center;
  gap: 6rem;
  cursor: pointer;
  padding: 2rem 0;
`;

const ToggleTrack = styled.div<{ $active?: boolean }>`
  width: 32rem;
  height: 16rem;
  border-radius: 8rem;
  background: ${props => props.$active ? SUCCESS_GREEN : 'var(--textColorDimmer)'};
  position: relative;
`;

const ToggleThumb = styled.div<{ $active?: boolean }>`
  width: 12rem;
  height: 12rem;
  border-radius: 6rem;
  background: white;
  position: absolute;
  top: 2rem;
  left: ${props => props.$active ? '18rem' : '2rem'};
`;

const ToggleLabel = styled.span<{ $dimmed?: boolean }>`
  font-size: 11rem;
  color: ${props => props.$dimmed ? 'var(--textColorDimmer)' : 'var(--textColor)'};
`;

// =============================================================================
// ZONE COLOR PICKER
// =============================================================================

const ZoneColorPicker = styled.div`
  display: flex;
  gap: 6rem;
  padding-top: 10rem;
  border-top: 1rem solid rgba(255, 255, 255, 0.06);
`;

const ColorSwatch = styled.div<{ $active?: boolean }>`
  width: 20rem;
  height: 20rem;
  border-radius: 4rem;
  cursor: pointer;
  border: 2rem solid ${props => props.$active ? 'white' : 'transparent'};
  transition: transform 0.1s ease, border-color 0.15s ease;

  &:hover {
    transform: scale(1.1);
  }
`;

// =============================================================================
// DELETE CONFIRMATION MODAL
// =============================================================================

const ModalOverlay = styled.div`
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  background: rgba(0, 0, 0, 0.7);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 100;
`;

const ModalContent = styled.div`
  background: rgba(30, 35, 45, 0.98);
  border-radius: 12rem;
  padding: 24rem;
  max-width: 320rem;
  text-align: center;
  border: 1rem solid rgba(255, 255, 255, 0.1);
`;

const ModalTitle = styled.div`
  font-size: 16rem;
  font-weight: 600;
  color: var(--textColor);
  margin-bottom: 8rem;
`;

const ModalText = styled.div`
  font-size: 12rem;
  color: var(--textColorDim);
  margin-bottom: 20rem;
  line-height: 1.4;
`;

const ModalButtons = styled.div`
  display: flex;
  gap: 10rem;
  justify-content: center;
`;

const ModalButton = styled.button<{ $danger?: boolean }>`
  padding: 10rem 20rem;
  border: none;
  border-radius: 6rem;
  font-size: 12rem;
  font-weight: 600;
  cursor: pointer;
  background: ${props => props.$danger ? 'rgba(239, 68, 68, 0.8)' : 'rgba(255, 255, 255, 0.1)'};
  color: var(--textColor);

  &:hover {
    background: ${props => props.$danger ? 'rgba(239, 68, 68, 1)' : 'rgba(255, 255, 255, 0.2)'};
  }
`;

// =============================================================================
// INSTRUCTIONS
// =============================================================================

const InstructionList = styled.div`
  background: rgba(0, 0, 0, 0.2);
  border-radius: 6rem;
  padding: 12rem;
`;

const InstructionStep = styled.div`
  display: flex;
  gap: 12rem;
  padding: 10rem 0;

  &:not(:last-child) {
    border-bottom: 1rem solid rgba(255, 255, 255, 0.08);
  }
`;

const StepNumber = styled.div`
  width: 22rem;
  height: 22rem;
  background: rgba(245, 158, 11, 0.2);
  color: ${TCZ_ORANGE_LIGHT};
  border-radius: 50%;
  display: flex;
  align-items: center;
  justify-content: center;
  font-size: 11rem;
  font-weight: 600;
  flex-shrink: 0;
`;

const StepText = styled.div`
  font-size: 12rem;
  color: var(--textColorDim);
  line-height: 1.5;
  padding-top: 2rem;
`;

const SectionTitle = styled.div`
  color: var(--textColorDim);
  font-size: 11rem;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  padding-bottom: 8rem;
  border-bottom: 1rem solid rgba(255, 255, 255, 0.1);
`;

// Service Vehicles Info
// V426.72: italic entfernt — präventiv für Non-Latin Lokalisierung
const ServiceInfo = styled.div`
  font-size: 10rem;
  color: var(--textColorDimmer);
  margin-top: 4rem;
`;

// Templates placeholder
const TemplatesPlaceholder = styled.div`
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 40rem 20rem;
  gap: 12rem;
`;

const TemplatesIcon = styled.div`
  font-size: 32rem;
  color: var(--textColorDimmer);
`;

const TemplatesText = styled.div`
  font-size: 13rem;
  color: var(--textColorDim);
  text-align: center;
`;

// =============================================================================
// DATA BINDING
// =============================================================================

const rawDataBinding = bindValue<string>('C2VM.TLE', 'GetMobilityHubPanelData', '{}');

// =============================================================================
// INTERFACES
// =============================================================================

interface ZoneListItem {
  entity: number;
  zoneId: number;
  name: string;
  colorHex: string;
  isActive: boolean;
  // TCZ Rules
  speedLimitEnabled: boolean;
  speedLimitKmh: number;
  throughTrafficEnabled: boolean;
  throughTrafficPenalty: number;
  vehicleRestrictions: number;  // Bitfield
  presetType: number;
  activeRuleCount: number;
}

interface TCZPanelData {
  isDrawingZone: boolean;
  zonePointCount: number;
  maxZonePoints: number;
  minZonePoints: number;
  zoneTargetHub: number;
  zoneList: ZoneListItem[];
}

// =============================================================================
// HELPERS
// =============================================================================

type TabId = 'dashboard' | 'zones' | 'templates';

const VEHICLE_TYPES: Array<{ flag: number; labelKey: string; labelFallback: string; icon: ((props: any) => JSX.Element) | null }> = [
  { flag: 1,   labelKey: 'TCZ_PrivateCars',   labelFallback: 'PKW',           icon: Car },
  { flag: 2,   labelKey: 'TCZ_DeliveryVans',  labelFallback: 'Delivery Vans', icon: null },
  { flag: 4,   labelKey: 'TCZ_HeavyTrucks',   labelFallback: 'Heavy Trucks',  icon: null },
  { flag: 8,   labelKey: 'TCZ_Buses',         labelFallback: 'Buses',         icon: Bus },
  { flag: 16,  labelKey: 'TCZ_Taxis',         labelFallback: 'Taxis',         icon: null },
];

const PRESETS = [
  { value: 1, labelKey: 'TCZ_PresetResidential',   labelFallback: 'Residential' },
  { value: 2, labelKey: 'TCZ_PresetCityCenter',    labelFallback: 'City Center' },
  { value: 3, labelKey: 'TCZ_PresetSchoolZone',    labelFallback: 'School Zone' },
  { value: 4, labelKey: 'TCZ_PresetCommercial',    labelFallback: 'Commercial' },
  { value: 5, labelKey: 'TCZ_PresetIndustrial',    labelFallback: 'Industrial' },
  { value: 6, labelKey: 'TCZ_PresetResidentsOnly', labelFallback: 'Residents Only' },
  { value: 7, labelKey: 'TCZ_PresetLowEmission',   labelFallback: 'Low Emission Zone' },
];

const SPEED_VALUES = [20, 30, 40, 50, 60, 80, 100, 120];

const ZONE_COLORS = ['#3B82F6', '#22C55E', '#F97316', '#A855F7', '#EF4444', '#14B8A6', '#EC4899', '#F59E0B'];

const isRestricted = (restrictions: number, flag: number): boolean => {
  return (restrictions & flag) !== 0;
};

const countBits = (n: number): number => {
  let count = 0;
  let val = n;
  while (val) { count += val & 1; val >>= 1; }
  return count;
};

// =============================================================================
// MAIN COMPONENT
// =============================================================================

interface MobilityHubPanelProps {
  onClose: () => void;
}

export const MobilityHubPanel = ({ onClose }: MobilityHubPanelProps) => {
  // V402.3.1 FE-C5: Hooks IMMER zuerst — Rules of Hooks Violation Fix
  const locale = useContext(LocaleContext);
  const rawData = useValue(rawDataBinding);

  // Early return NACH den Hooks (nicht davor!)
  if (!TCZ_ENABLED) {
    return null; // TCZ frozen
  }
  const [data, setData] = useState<TCZPanelData | null>(null);
  const [activeTab, setActiveTab] = useState<TabId>('zones');
  const [expandedZones, setExpandedZones] = useState<Set<number>>(new Set());
  const [deleteModalZone, setDeleteModalZone] = useState<{ zoneId: number; name: string } | null>(null);
  const [editingZoneName, setEditingZoneName] = useState<{ zoneId: number; name: string } | null>(null);

  // Localization helper
  const t = useCallback((key: string, fallback: string) => {
    return getString(locale, key) || fallback;
  }, [locale]);

  // Panel open/close effect
  useEffect(() => {
    trigger("C2VM.TLE", "SetMobilityHubPanelOpen", true);
    return () => {
      trigger("C2VM.TLE", "SetMobilityHubPanelOpen", false);
    };
  }, []);

  // Parse data
  useEffect(() => {
    if (!rawData || rawData === '{}') {
      setData(null);
      return;
    }
    try {
      setData(JSON.parse(rawData));
    } catch (e) {
      console.error("Failed to parse TCZPanelData:", e);
    }
  }, [rawData]);

  // Derived: dashboard stats
  const dashboardStats = useMemo(() => {
    if (!data?.zoneList) return { total: 0, active: 0, withSpeed: 0, withRestrictions: 0 };
    const total = data.zoneList.length;
    const active = data.zoneList.filter(z => z.isActive).length;
    const withSpeed = data.zoneList.filter(z => z.speedLimitEnabled).length;
    const withRestrictions = data.zoneList.filter(z => (z.vehicleRestrictions & 0x1F) !== 0).length;
    return { total, active, withSpeed, withRestrictions };
  }, [data]);

  // Toggle zone expansion
  const toggleZoneExpanded = useCallback((zoneId: number) => {
    setExpandedZones(prev => {
      const next = new Set(prev);
      if (next.has(zoneId)) {
        next.delete(zoneId);
      } else {
        next.add(zoneId);
      }
      return next;
    });
  }, []);

  // Zone name save handler
  const handleSaveZoneName = useCallback((zoneId: number, newName: string) => {
    const trimmedName = newName.trim();
    trigger("C2VM.TLE", "CallRenameZone", JSON.stringify({ zoneId, name: trimmedName }));
    setEditingZoneName(null);
  }, []);

  // Generate quick summary for zone card
  const getZoneSummary = useCallback((zone: ZoneListItem): string => {
    const parts: string[] = [];
    if (zone.speedLimitEnabled && zone.speedLimitKmh > 0) {
      parts.push(`${zone.speedLimitKmh} km/h`);
    }
    if (zone.throughTrafficEnabled && zone.throughTrafficPenalty > 0) {
      parts.push(`-${zone.throughTrafficPenalty}%`);
    }
    const restrictionCount = countBits(zone.vehicleRestrictions & 0x1F);
    if (restrictionCount > 0) {
      parts.push(`${restrictionCount} ${t('TCZ_Restricted', 'restr.')}`);
    }
    if (zone.vehicleRestrictions & 256) {
      parts.push(t('TCZ_LEZ', 'LEZ'));
    }
    return parts.length > 0 ? parts.join(' | ') : t('TCZ_NoRules', 'No rules');
  }, [t]);

  // === TRIGGER HANDLERS ===

  const handleSetSpeedLimit = useCallback((zoneId: number, enabled: boolean, speedKmh: number) => {
    trigger("C2VM.TLE", "CallSetZoneSpeedLimit", JSON.stringify({ zoneId, enabled, speedKmh }));
  }, []);

  const handleSetThroughTraffic = useCallback((zoneId: number, enabled: boolean, penalty: number) => {
    trigger("C2VM.TLE", "CallSetZoneThroughTraffic", JSON.stringify({ zoneId, enabled, penalty }));
  }, []);

  const handleChangeThroughTraffic = useCallback((zoneId: number, currentPenalty: number, delta: number) => {
    const newPenalty = Math.max(0, Math.min(100, currentPenalty + delta));
    trigger("C2VM.TLE", "CallSetZoneThroughTraffic", JSON.stringify({ zoneId, enabled: true, penalty: newPenalty }));
  }, []);

  const handleSetVehicleRestriction = useCallback((zoneId: number, flag: number, restricted: boolean) => {
    trigger("C2VM.TLE", "CallSetZoneVehicleRestriction", JSON.stringify({ zoneId, flag, restricted }));
  }, []);

  const handleApplyPreset = useCallback((zoneId: number, preset: number) => {
    trigger("C2VM.TLE", "CallApplyZonePreset", JSON.stringify({ zoneId, preset }));
  }, []);

  const handleSetZoneActive = useCallback((zoneId: number, active: boolean) => {
    trigger("C2VM.TLE", "CallSetZoneActive", JSON.stringify({ zoneId, active }));
  }, []);

  const handleDeleteZone = useCallback((zoneId: number) => {
    trigger("C2VM.TLE", "CallDeleteZone", JSON.stringify({ zoneId }));
    setDeleteModalZone(null);
  }, []);

  const handleTabChange = useCallback((tab: TabId) => {
    setActiveTab(tab);
  }, []);

  if (!data) return null;

  // =========================================================================
  // RENDER: DASHBOARD TAB
  // =========================================================================
  const renderDashboard = () => (
    <>
      <StatsRow>
        <StatBox>
          <StatValue>{dashboardStats.total}</StatValue>
          <StatLabel>{t('TCZ_ExistingZones', 'Zones')}</StatLabel>
        </StatBox>
        <StatBox>
          <StatValue>{dashboardStats.active}</StatValue>
          <StatLabel>{t('TCZ_ActiveZones', 'Active')}</StatLabel>
        </StatBox>
        <StatBox>
          <StatValue>{dashboardStats.withSpeed}</StatValue>
          <StatLabel>{t('TCZ_WithSpeedLimit', 'Speed Limit')}</StatLabel>
        </StatBox>
      </StatsRow>

      {data.zoneList && data.zoneList.length > 0 && (
        <>
          <SectionTitle>{t('TCZ_ExistingZones', 'Zones')}</SectionTitle>
          <ZoneListContainer>
            {data.zoneList.map((zone) => (
              <DashboardZoneCard key={zone.zoneId} $color={zone.colorHex}>
                <ZoneColorIndicator style={{ backgroundColor: zone.colorHex }} />
                <DashboardZoneName>{zone.name}</DashboardZoneName>
                <DashboardZoneSummary>{getZoneSummary(zone)}</DashboardZoneSummary>
                <DashboardZoneStatus $active={zone.isActive}>
                  {zone.isActive ? t('TCZ_ZoneActive', 'Active') : t('TCZ_ZoneInactive', 'Off')}
                </DashboardZoneStatus>
              </DashboardZoneCard>
            ))}
          </ZoneListContainer>
        </>
      )}

      {(!data.zoneList || data.zoneList.length === 0) && (
        <div style={{ textAlign: 'center', padding: '20rem', color: 'var(--textColorDim)', fontSize: '12rem' }}>
          {t('TCZ_NoZonesHint', 'No zones yet. Switch to the Zones tab to create your first zone.')}
        </div>
      )}
    </>
  );

  // =========================================================================
  // RENDER: ZONES TAB
  // =========================================================================
  const renderZones = () => (
    <>
      {/* DRAWING OVERLAY */}
      {data.isDrawingZone && (
        <DrawingOverlay>
          <DrawingText>
            {`${t('TCZ_DrawingZone', 'Drawing zone...')} (${data.zonePointCount}/${data.maxZonePoints})`}
          </DrawingText>
          <Button $variant="danger" onClick={() => trigger("C2VM.TLE", "CallCancelZoneDrawing", "{}")}>
            {t('TCZ_Cancel', 'Cancel')}
          </Button>
        </DrawingOverlay>
      )}

      {/* DRAW NEW ZONE BUTTON */}
      {!data.isDrawingZone && (
        <Button
          $variant="primary"
          onClick={() => trigger("C2VM.TLE", "CallStartZoneDrawing", "{}")}
        >
          {`[+] ${t('TCZ_DrawZone', 'Draw Zone')}`}
        </Button>
      )}

      {/* ZONE LIST */}
      {data.zoneList && data.zoneList.length > 0 && (
        <ZoneListContainer>
          {data.zoneList.map((zone) => {
            const isExpanded = expandedZones.has(zone.zoneId);
            const isEditingName = editingZoneName?.zoneId === zone.zoneId;

            return (
              <ZoneCard key={zone.zoneId} $color={zone.colorHex} $inactive={!zone.isActive}>
                {/* ZONE CARD HEADER */}
                <ZoneCardHeader onClick={() => {
                  if (!isEditingName) toggleZoneExpanded(zone.zoneId);
                }}>
                  <ExpandIndicator $expanded={isExpanded}>
                    <ChevronDown style={{ width: '16rem', height: '16rem' }} />
                  </ExpandIndicator>
                  <ZoneColorIndicator style={{ backgroundColor: zone.colorHex }} />

                  {isEditingName ? (
                    <ZoneNameInput
                      value={editingZoneName.name}
                      onChange={(e: React.ChangeEvent<HTMLInputElement>) => setEditingZoneName({ zoneId: zone.zoneId, name: e.target.value })}
                      onBlur={() => handleSaveZoneName(zone.zoneId, editingZoneName.name)}
                      onKeyDown={(e: React.KeyboardEvent) => {
                        if (e.key === 'Enter') handleSaveZoneName(zone.zoneId, editingZoneName.name);
                        if (e.key === 'Escape') setEditingZoneName(null);
                      }}
                      onClick={(e: React.MouseEvent) => e.stopPropagation()}
                      autoFocus
                    />
                  ) : (
                    <ZoneName
                      onClick={(e: React.MouseEvent) => {
                        e.stopPropagation();
                        setEditingZoneName({ zoneId: zone.zoneId, name: zone.name });
                      }}
                    >
                      {zone.name}
                    </ZoneName>
                  )}

                  <ZoneSummary>{getZoneSummary(zone)}</ZoneSummary>

                  {zone.presetType > 0 && (
                    <PresetBadge>
                      {t(PRESETS.find(p => p.value === zone.presetType)?.labelKey || 'TCZ_PresetCustom',
                         PRESETS.find(p => p.value === zone.presetType)?.labelFallback || 'Custom')}
                    </PresetBadge>
                  )}

                  <ZoneDeleteButton
                    onClick={(e: React.MouseEvent) => {
                      e.stopPropagation();
                      setDeleteModalZone({ zoneId: zone.zoneId, name: zone.name });
                    }}
                  >
                    {'\u00D7'}
                  </ZoneDeleteButton>
                </ZoneCardHeader>

                {/* ZONE DETAILS (EXPANDED) */}
                <ZoneDetails $expanded={isExpanded}>

                  {/* --- PRESET --- */}
                  <RuleSection>
                    <RuleSectionHeader>{t('TCZ_SectionPreset', 'Preset')}</RuleSectionHeader>
                    <PresetRow>
                      {PRESETS.map(preset => (
                        <PresetButton
                          key={preset.value}
                          $active={zone.presetType === preset.value}
                          onClick={() => handleApplyPreset(zone.zoneId, preset.value)}
                        >
                          {t(preset.labelKey, preset.labelFallback)}
                        </PresetButton>
                      ))}
                    </PresetRow>
                    {zone.presetType === 0 && (
                      <div style={{ fontSize: '10rem', color: 'var(--textColorDimmer)', marginTop: '4rem', fontStyle: 'italic' }}>
                        {t('TCZ_PresetCustomInfo', 'Custom configuration')}
                      </div>
                    )}
                  </RuleSection>

                  <RuleDivider />

                  {/* --- SPEED LIMIT --- */}
                  <RuleSection>
                    <RuleSectionHeader>{t('TCZ_SectionSpeed', 'Speed Limit')}</RuleSectionHeader>
                    <RuleToggle
                      $active={zone.speedLimitEnabled}
                      onClick={() => handleSetSpeedLimit(zone.zoneId, !zone.speedLimitEnabled, zone.speedLimitKmh)}
                    >
                      <ToggleTrack $active={zone.speedLimitEnabled}>
                        <ToggleThumb $active={zone.speedLimitEnabled} />
                      </ToggleTrack>
                      <ToggleLabel $dimmed={!zone.speedLimitEnabled}>{t('TCZ_SpeedEnabled', 'Speed limit active')}</ToggleLabel>
                    </RuleToggle>
                    {zone.speedLimitEnabled && (
                      <SpeedButtonRow>
                        {SPEED_VALUES.map(speed => (
                          <SpeedButton
                            key={speed}
                            $active={zone.speedLimitKmh === speed}
                            onClick={() => handleSetSpeedLimit(zone.zoneId, true, speed)}
                          >
                            {speed}
                          </SpeedButton>
                        ))}
                      </SpeedButtonRow>
                    )}
                  </RuleSection>

                  <RuleDivider />

                  {/* --- THROUGH-TRAFFIC CONTROL --- */}
                  <RuleSection>
                    <RuleSectionHeader>{t('TCZ_SectionThroughTraffic', 'Through-Traffic')}</RuleSectionHeader>
                    <RuleToggle
                      $active={zone.throughTrafficEnabled}
                      onClick={() => handleSetThroughTraffic(zone.zoneId, !zone.throughTrafficEnabled, zone.throughTrafficPenalty)}
                    >
                      <ToggleTrack $active={zone.throughTrafficEnabled}>
                        <ToggleThumb $active={zone.throughTrafficEnabled} />
                      </ToggleTrack>
                      <ToggleLabel $dimmed={!zone.throughTrafficEnabled}>{t('TCZ_ThroughTrafficEnabled', 'Through-traffic control active')}</ToggleLabel>
                    </RuleToggle>
                    {zone.throughTrafficEnabled && (
                      <>
                        <div style={{ fontSize: '11rem', color: 'var(--textColorDim)', marginBottom: '4rem' }}>
                          {`${t('TCZ_Penalty', 'Penalty')}: ${zone.throughTrafficPenalty}%`}
                        </div>
                        <ThroughTrafficRow>
                          <ThroughTrafficButton onClick={() => handleChangeThroughTraffic(zone.zoneId, zone.throughTrafficPenalty, -10)}>
                            -10
                          </ThroughTrafficButton>
                          <ThroughTrafficValue>{zone.throughTrafficPenalty}%</ThroughTrafficValue>
                          <ThroughTrafficButton onClick={() => handleChangeThroughTraffic(zone.zoneId, zone.throughTrafficPenalty, 10)}>
                            +10
                          </ThroughTrafficButton>
                        </ThroughTrafficRow>
                      </>
                    )}
                  </RuleSection>

                  <RuleDivider />

                  {/* --- VEHICLE FILTER --- */}
                  <RuleSection>
                    <RuleSectionHeader>{t('TCZ_SectionVehicles', 'Vehicle Filter')}</RuleSectionHeader>
                    <VehicleChipRow>
                      {VEHICLE_TYPES.map(vt => {
                        const restricted = isRestricted(zone.vehicleRestrictions, vt.flag);
                        const IconComponent = vt.icon;
                        return (
                          <VehicleChip
                            key={vt.flag}
                            $restricted={restricted}
                            onClick={() => handleSetVehicleRestriction(zone.zoneId, vt.flag, !restricted)}
                          >
                            {IconComponent && (
                              <VehicleIcon>
                                <IconComponent style={{ width: '14rem', height: '14rem' }} />
                              </VehicleIcon>
                            )}
                            <ChipStatus $restricted={restricted}>
                              {restricted ? '[X]' : '[OK]'}
                            </ChipStatus>
                            {t(vt.labelKey, vt.labelFallback)}
                          </VehicleChip>
                        );
                      })}
                    </VehicleChipRow>
                    {/* LEZ (Low Emission Zone) - separate */}
                    {(() => {
                      const lezActive = isRestricted(zone.vehicleRestrictions, 256);
                      return (
                        <LEZChip
                          $active={lezActive}
                          onClick={() => handleSetVehicleRestriction(zone.zoneId, 256, !lezActive)}
                        >
                          <LEZStatus $active={lezActive}>{lezActive ? '[OK]' : '[ ]'}</LEZStatus>
                          {t('TCZ_LowEmissionZone', 'Low Emission Zone (EVs only)')}
                        </LEZChip>
                      );
                    })()}
                    <ServiceInfo>{t('TCZ_ServiceVehiclesInfo', 'Emergency vehicles always allowed')}</ServiceInfo>
                  </RuleSection>

                  <RuleDivider />

                  {/* --- ZONE SETTINGS --- */}
                  <RuleSection>
                    <RuleSectionHeader>{t('TCZ_SectionSettings', 'Settings')}</RuleSectionHeader>

                    {/* Zone Color */}
                    <div style={{ fontSize: '11rem', color: 'var(--textColorDim)', marginBottom: '6rem' }}>
                      {t('MH_ZoneColor', 'Zone Color')}
                    </div>
                    <ZoneColorPicker>
                      {ZONE_COLORS.map((color, index) => (
                        <ColorSwatch
                          key={color}
                          style={{ backgroundColor: color }}
                          $active={zone.colorHex.toUpperCase() === color}
                          onClick={() => trigger("C2VM.TLE", "CallSetZoneColor", JSON.stringify({ zoneId: zone.zoneId, colorIndex: index }))}
                        />
                      ))}
                    </ZoneColorPicker>

                    {/* Zone Active Toggle */}
                    <div style={{ marginTop: '10rem' }}>
                      <RuleToggle
                        $active={zone.isActive}
                        onClick={() => handleSetZoneActive(zone.zoneId, !zone.isActive)}
                      >
                        <ToggleTrack $active={zone.isActive}>
                          <ToggleThumb $active={zone.isActive} />
                        </ToggleTrack>
                        <ToggleLabel>
                          {zone.isActive
                            ? t('TCZ_ZoneActive', 'Zone active')
                            : t('TCZ_ZoneInactive', 'Zone disabled')}
                        </ToggleLabel>
                      </RuleToggle>
                    </div>
                  </RuleSection>

                </ZoneDetails>
              </ZoneCard>
            );
          })}
        </ZoneListContainer>
      )}

      {/* INSTRUCTIONS (only when no zones or not drawing) */}
      {!data.isDrawingZone && (
        <>
          <SectionTitle>{t('TCZ_HowToUse', 'How to use')}</SectionTitle>
          <InstructionList>
            <InstructionStep>
              <StepNumber>1</StepNumber>
              <StepText>{t('TCZ_Instruction1', 'Click "[+] Draw Zone" to start')}</StepText>
            </InstructionStep>
            <InstructionStep>
              <StepNumber>2</StepNumber>
              <StepText>{t('TCZ_Instruction2', 'Place points on the map (min. 3)')}</StepText>
            </InstructionStep>
            <InstructionStep>
              <StepNumber>3</StepNumber>
              <StepText>{t('TCZ_Instruction3', 'Click start point to close the zone')}</StepText>
            </InstructionStep>
            <InstructionStep>
              <StepNumber>4</StepNumber>
              <StepText>{t('TCZ_Instruction4', 'Configure rules in the zone editor')}</StepText>
            </InstructionStep>
          </InstructionList>
        </>
      )}
    </>
  );

  // =========================================================================
  // RENDER: TEMPLATES TAB
  // =========================================================================
  const renderTemplates = () => (
    <TemplatesPlaceholder>
      <TemplatesIcon>[TPL]</TemplatesIcon>
      <TemplatesText>{t('TCZ_TemplatesTitle', 'Zone Templates')}</TemplatesText>
      <TemplatesText style={{ fontSize: '11rem', color: 'var(--textColorDimmer)' }}>
        {t('TCZ_TemplatesComingSoon', 'Save and reuse zone configurations. Coming in a future update.')}
      </TemplatesText>
    </TemplatesPlaceholder>
  );

  return (
    <PanelContainer>
      {/* HEADER */}
      <PanelHeader>
        <PanelTitle>
          <TitleIcon>[TCZ]</TitleIcon>
          {t('TCZ_Title', 'Traffic Control Zones')}
        </PanelTitle>
        <CloseButton onClick={onClose}>{'\u00D7'}</CloseButton>
      </PanelHeader>

      {/* TAB BAR (outside ContentArea — does not scroll) */}
      <TabBar>
        <TabButton $active={activeTab === 'dashboard'} onClick={() => handleTabChange('dashboard')}>
          {t('TCZ_TabDashboard', 'Dashboard')}
        </TabButton>
        <TabButton $active={activeTab === 'zones'} onClick={() => handleTabChange('zones')}>
          {t('TCZ_TabZones', 'Zones')}
        </TabButton>
        <TabButton $active={activeTab === 'templates'} onClick={() => handleTabChange('templates')}>
          {t('TCZ_TabTemplates', 'Templates')}
        </TabButton>
      </TabBar>

      {/* SCROLLABLE CONTENT */}
      <ContentArea>
        {activeTab === 'dashboard' && renderDashboard()}
        {activeTab === 'zones' && renderZones()}
        {activeTab === 'templates' && renderTemplates()}
      </ContentArea>

      {/* DELETE CONFIRMATION MODAL */}
      {deleteModalZone && (
        <ModalOverlay onClick={() => setDeleteModalZone(null)}>
          <ModalContent onClick={(e: React.MouseEvent) => e.stopPropagation()}>
            <ModalTitle>{t('TCZ_DeleteTitle', 'Delete Zone?')}</ModalTitle>
            <ModalText>
              {`${t('TCZ_DeleteConfirm', 'Are you sure you want to delete')} "${deleteModalZone.name}"?`}
            </ModalText>
            <ModalText style={{ fontSize: '10rem', color: 'var(--textColorDimmer)' }}>
              {t('TCZ_DeleteConfirm2', 'This action cannot be undone.')}
            </ModalText>
            <ModalButtons>
              <ModalButton onClick={() => setDeleteModalZone(null)}>
                {t('MH_Cancel', 'Cancel')}
              </ModalButton>
              <ModalButton $danger onClick={() => handleDeleteZone(deleteModalZone.zoneId)}>
                {t('MH_Delete', 'Delete')}
              </ModalButton>
            </ModalButtons>
          </ModalContent>
        </ModalOverlay>
      )}
    </PanelContainer>
  );
};

export default MobilityHubPanel;
