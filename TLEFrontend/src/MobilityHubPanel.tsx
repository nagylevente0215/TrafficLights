/**
 * MobilityHubPanel.tsx - V350
 * 
 * V350 NEW:
 * - Zone Drawing Mode für P+R Zonen
 * - Neuer "Zonen" Tab
 * - Zone Drawing Status Overlay
 * 
 * V320 Performance Fixes:
 * - filter: brightness() entfernt (Performance-Killer!)
 * - Hover-Effekte jetzt mit direkten Farbänderungen wie GreenWavePanel
 * 
 * V319 CRITICAL FIX:
 * - TriggerBinding braucht trigger() aus cs2/api, NICHT engine.call()!
 * - Alle Handler jetzt mit trigger("C2VM.TLE", "BindingName", data)
 * 
 * Design angelehnt an GreenWavePanel:
 * - CS2 native CSS-Variablen (var(--panelColorNormal), etc.)
 * - Eigene Akzentfarbe: Mobility Blue (wie Werder Green bei GW)
 * - Konsistentes Layout mit TTE
 * - Kein calc() oder andere nicht-unterstuetzte CSS-Features
 */

import { useContext, useCallback, useEffect, useState } from 'react';
import styled from 'styled-components';
import { bindValue, useValue, trigger } from 'cs2/api';
import { LocaleContext } from '@/context';
import { getString } from '@/localisations';

// === MOBILITY HUB COLORS (wie Werder Green, aber in Blau) ===
const MOBILITY_BLUE = "rgba(59, 130, 246, 1)";
const MOBILITY_BLUE_LIGHT = "rgba(96, 165, 250, 1)";
const MOBILITY_BLUE_DARK = "rgba(37, 99, 235, 1)";
const MOBILITY_GLOW = "0 0 15rem rgba(59, 130, 246, 0.5)";

// Semantic colors (konsistent mit TLE)
const SUCCESS_GREEN = "rgba(34, 197, 94, 1)";
const WARNING_ORANGE = "rgba(245, 158, 11, 1)";
const DANGER_RED = "rgba(239, 68, 68, 1)";

// =============================================================================
// STYLED COMPONENTS - MAIN LAYOUT
// =============================================================================

const PanelContainer = styled.div`
  width: 380rem;
  min-width: 340rem;
  max-width: 420rem;
  background-color: var(--panelColorNormal);
  backdrop-filter: var(--panelBlur);
  color: var(--textColor);
  display: flex;
  flex-direction: column;
  position: relative;
  border-left: 4rem solid ${MOBILITY_BLUE};
`;

const PanelHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  background: linear-gradient(135deg, ${MOBILITY_BLUE} 0%, ${MOBILITY_BLUE_DARK} 100%);
  padding: 14rem 20rem;
  box-shadow: ${MOBILITY_GLOW};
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
// TAB NAVIGATION
// =============================================================================

const TabBar = styled.div`
  display: flex;
  background: rgba(0, 0, 0, 0.2);
  border-bottom: 1rem solid rgba(255, 255, 255, 0.1);
`;

const Tab = styled.button<{ $active?: boolean }>`
  flex: 1;
  padding: 12rem 16rem;
  background: ${props => props.$active ? 'rgba(59, 130, 246, 0.15)' : 'transparent'};
  border: none;
  border-bottom: 2rem solid ${props => props.$active ? MOBILITY_BLUE : 'transparent'};
  color: ${props => props.$active ? 'white' : 'var(--textColorDim)'};
  font-size: 12rem;
  font-weight: 500;
  cursor: pointer;
  transition: all 0.15s;
  
  &:hover {
    background: rgba(255, 255, 255, 0.05);
    color: var(--textColor);
  }
`;

// =============================================================================
// CONTENT AREA
// =============================================================================

const ContentArea = styled.div`
  padding: 16rem;
  display: flex;
  flex-direction: column;
  gap: 16rem;
  max-height: 550rem;
  overflow-y: auto;
`;

const Section = styled.div`
  display: flex;
  flex-direction: column;
  gap: 12rem;
`;

const SectionTitle = styled.div`
  color: var(--textColorDim);
  font-size: 11rem;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  padding-bottom: 8rem;
  border-bottom: 1rem solid rgba(255, 255, 255, 0.1);
`;

// =============================================================================
// STATS ROW
// =============================================================================

const StatsRow = styled.div`
  display: flex;
  gap: 10rem;
`;

const StatBox = styled.div<{ $color?: string }>`
  flex: 1;
  background: rgba(0, 0, 0, 0.2);
  border-radius: 6rem;
  padding: 12rem;
  text-align: center;
  border-left: 3rem solid ${props => props.$color || MOBILITY_BLUE};
`;

const StatValue = styled.div`
  font-size: 24rem;
  font-weight: 700;
  color: white;
  line-height: 1;
`;

const StatLabel = styled.div`
  font-size: 10rem;
  color: var(--textColorDim);
  text-transform: uppercase;
  margin-top: 6rem;
`;

// =============================================================================
// SELECTION CARD
// =============================================================================

const SelectionCard = styled.div<{ $active?: boolean }>`
  background: ${props => props.$active ? 'rgba(59, 130, 246, 0.1)' : 'rgba(0, 0, 0, 0.2)'};
  border: 1rem solid ${props => props.$active ? 'rgba(59, 130, 246, 0.4)' : 'rgba(255, 255, 255, 0.1)'};
  border-radius: 8rem;
  padding: 16rem;
`;

const SelectionHeader = styled.div`
  display: flex;
  align-items: center;
  gap: 10rem;
  margin-bottom: 12rem;
`;

const SelectionIcon = styled.span`
  font-size: 18rem;
`;

const SelectionTitle = styled.div`
  font-size: 14rem;
  font-weight: 600;
  color: var(--textColor);
`;

const SelectionHint = styled.p`
  font-size: 12rem;
  color: var(--textColorDim);
  margin: 0 0 16rem 0;
  line-height: 1.5;
`;

// =============================================================================
// ENTITY INFO
// =============================================================================

const EntityInfo = styled.div`
  background: rgba(0, 0, 0, 0.25);
  border-radius: 6rem;
  padding: 12rem;
  margin-bottom: 12rem;
`;

const EntityRow = styled.div`
  display: flex;
  justify-content: space-between;
  align-items: center;
  padding: 8rem 0;
  
  &:not(:last-child) {
    border-bottom: 1rem solid rgba(255, 255, 255, 0.08);
  }
`;

const EntityLabel = styled.span`
  font-size: 12rem;
  color: var(--textColorDim);
`;

const EntityValue = styled.span`
  font-size: 12rem;
  color: var(--textColor);
  font-weight: 500;
`;

const EntityBadge = styled.span<{ $type?: 'transit' | 'parking' | 'hub' }>`
  display: flex;
  flex-direction: row;
  align-self: flex-start;
  align-items: center;
  gap: 4rem;
  padding: 4rem 8rem;
  border-radius: 4rem;
  font-size: 11rem;
  font-weight: 500;
  margin-left: auto;
  background: ${props => {
    switch (props.$type) {
      case 'transit': return 'rgba(59, 130, 246, 0.2)';
      case 'parking': return 'rgba(245, 158, 11, 0.2)';
      case 'hub': return 'rgba(34, 197, 94, 0.2)';
      default: return 'rgba(255, 255, 255, 0.1)';
    }
  }};
  color: ${props => {
    switch (props.$type) {
      case 'transit': return MOBILITY_BLUE_LIGHT;
      case 'parking': return WARNING_ORANGE;
      case 'hub': return SUCCESS_GREEN;
      default: return 'var(--textColorDim)';
    }
  }};
`;

// =============================================================================
// BUTTONS
// =============================================================================

const ButtonGroup = styled.div`
  display: flex;
  gap: 8rem;
`;

const Button = styled.button<{ $variant?: 'primary' | 'success' | 'danger' | 'ghost' }>`
  flex: 1;
  padding: 12rem 16rem;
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
      default: // primary - Mobility Blue
        return `
          background: linear-gradient(135deg, ${MOBILITY_BLUE} 0%, ${MOBILITY_BLUE_DARK} 100%);
          color: white;
          box-shadow: ${MOBILITY_GLOW};
          &:hover { 
            background: linear-gradient(135deg, ${MOBILITY_BLUE_LIGHT} 0%, ${MOBILITY_BLUE} 100%);
          }
        `;
    }
  }}
`;

// =============================================================================
// LEVEL SELECTOR
// =============================================================================

const LevelSelector = styled.div`
  display: flex;
  gap: 8rem;
  margin-top: 12rem;
`;

const LevelButton = styled.button<{ $selected?: boolean }>`
  flex: 1;
  padding: 12rem 8rem;
  border: 1rem solid ${props => props.$selected ? MOBILITY_BLUE : 'rgba(255, 255, 255, 0.15)'};
  border-radius: 6rem;
  background: ${props => props.$selected ? 'rgba(59, 130, 246, 0.15)' : 'transparent'};
  cursor: pointer;
  transition: all 0.15s;
  
  &:hover {
    border-color: ${MOBILITY_BLUE};
    background: rgba(59, 130, 246, 0.1);
  }
`;

const LevelIcon = styled.div`
  font-size: 16rem;
  margin-bottom: 4rem;
`;

const LevelName = styled.div<{ $selected?: boolean }>`
  font-size: 11rem;
  font-weight: 500;
  color: ${props => props.$selected ? MOBILITY_BLUE_LIGHT : 'var(--textColorDim)'};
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
  background: rgba(59, 130, 246, 0.2);
  color: ${MOBILITY_BLUE_LIGHT};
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

// =============================================================================
// V345: HUB LIST STYLED COMPONENTS
// =============================================================================

const HubListContainer = styled.div`
  display: flex;
  flex-direction: column;
  gap: 10rem;
`;

const HubCard = styled.div`
  background: rgba(0, 0, 0, 0.25);
  border-radius: 8rem;
  padding: 14rem;
  border-left: 3rem solid ${MOBILITY_BLUE};
  transition: background 0.15s ease;
  
  &:hover {
    background: rgba(0, 0, 0, 0.35);
  }
`;

const HubCardHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 10rem;
`;

const HubName = styled.div`
  font-size: 13rem;
  font-weight: 600;
  color: var(--textColor);
  display: flex;
  align-items: center;
  gap: 8rem;
`;

const HubLevel = styled.span`
  color: ${MOBILITY_BLUE_LIGHT};
  font-size: 12rem;
`;

const HubEntityId = styled.span`
  font-size: 10rem;
  color: var(--textColorDim);
  background: rgba(255, 255, 255, 0.08);
  padding: 2rem 6rem;
  border-radius: 4rem;
`;

const HubStatsRow = styled.div`
  display: flex;
  gap: 16rem;
  margin-bottom: 8rem;
  flex-wrap: wrap;
`;

const HubStat = styled.div`
  display: flex;
  flex-direction: column;
  gap: 2rem;
`;

const HubStatLabel = styled.div`
  font-size: 9rem;
  color: var(--textColorDim);
  text-transform: uppercase;
  letter-spacing: 0.5px;
`;

const HubStatValue = styled.div`
  font-size: 14rem;
  font-weight: 600;
  color: var(--textColor);
`;

const ProgressBarContainer = styled.div`
  margin-top: 8rem;
`;

const ProgressBarLabel = styled.div`
  display: flex;
  justify-content: space-between;
  margin-bottom: 4rem;
  font-size: 10rem;
`;

const ProgressBarOuter = styled.div`
  height: 8rem;
  background: rgba(0, 0, 0, 0.3);
  border-radius: 4rem;
  overflow: hidden;
`;

interface ProgressBarInnerProps {
  $percentage: number;
  $color: string;
}

const ProgressBarInner = styled.div<ProgressBarInnerProps>`
  height: 100%;
  width: ${props => Math.min(props.$percentage, 100)}%;
  background: ${props => props.$color};
  border-radius: 4rem;
  transition: width 0.3s ease;
`;

const CarsPrevented = styled.div`
  display: flex;
  align-items: center;
  gap: 6rem;
  margin-top: 8rem;
  padding-top: 8rem;
  border-top: 1rem solid rgba(255, 255, 255, 0.08);
  font-size: 11rem;
  color: ${SUCCESS_GREEN};
`;

const CarsPreventedIcon = styled.span`
  font-size: 14rem;
`;

const HubSelectButton = styled.div`
  margin-top: 10rem;
  padding: 8rem 12rem;
  background: rgba(59, 130, 246, 0.15);
  color: ${MOBILITY_BLUE_LIGHT};
  border-radius: 6rem;
  font-size: 11rem;
  text-align: center;
  cursor: pointer;
  transition: background 0.15s ease;
  
  &:hover {
    background: rgba(59, 130, 246, 0.25);
  }
`;

const EmptyHubList = styled.div`
  text-align: center;
  padding: 30rem 20rem;
  color: var(--textColorDim);
`;

const EmptyIcon = styled.div`
  font-size: 32rem;
  margin-bottom: 12rem;
  opacity: 0.5;
`;

const EmptyText = styled.div`
  font-size: 12rem;
  line-height: 1.5;
`;

// =============================================================================
// DATA BINDING
// =============================================================================

const rawDataBinding = bindValue<string>('C2VM.TLE', 'GetMobilityHubPanelData', '{}');

// V345: Hub list item for overview
interface HubListItem {
  entity: number;
  prefabName: string;
  level: number;
  dailyPassengers: number;
  totalPassengers: number;
  connectedParkings: number;
  parkingCapacity: number;
  parkingOccupancy: number;
  estimatedCarsPrevented: number;
  peakHour: number;
  peakPassengers: number;
}

interface MobilityHubData {
  totalHubs: number;
  totalParkAndRide: number;
  estimatedCarTripsPrevented: number;
  parkingRadius: number;
  isSelectionMode: boolean;
  selectionFeedback: string;
  selectedEntity: number;
  selectedEntityType: string;
  isValidTransitStop: boolean;
  isValidParkingBuilding: boolean;
  isAlreadyHub: boolean;
  isAlreadyParkAndRide: boolean;
  hubLevel: number;
  hubDailyPassengers: number;
  prCapacity: number;
  prOccupancy: number;
  prDailyUsers: number;
  connectedParkings: Array<{
    entity: number;
    distance: number;
    capacity: number;
    occupancy: number;
    isExcluded: boolean;
  }>;
  // V345: Hub list for overview
  hubList: HubListItem[];
  // V350: Zone Drawing State
  isDrawingZone: boolean;
  zonePointCount: number;
  maxZonePoints: number;
  minZonePoints: number;
  zoneTargetHub: number;
}

// =============================================================================
// MAIN COMPONENT
// =============================================================================

interface MobilityHubPanelProps {
  onClose: () => void;
}

export const MobilityHubPanel = ({ onClose }: MobilityHubPanelProps) => {
  const locale = useContext(LocaleContext);
  const rawData = useValue(rawDataBinding);
  const [data, setData] = useState<MobilityHubData | null>(null);
  const [selectedLevel, setSelectedLevel] = useState(1);
  const [activeTab, setActiveTab] = useState<'select' | 'overview' | 'zones'>('select');
  
  // Localization helper
  const t = useCallback((key: string, fallback: string) => {
    return getString(locale, key) || fallback;
  }, [locale]);
  
  // Parse data
  useEffect(() => {
    if (!rawData || rawData === '{}') {
      setData(null);
      return;
    }
    try {
      setData(JSON.parse(rawData));
    } catch (e) {
      console.error("Failed to parse MobilityHubPanelData:", e);
    }
  }, [rawData]);
  
  // === HANDLERS ===
  
  const handleStartSelection = useCallback(() => {
    trigger("C2VM.TLE", "CallStartMobilityHubSelection", "{}");
  }, []);
  
  const handleCancelSelection = useCallback(() => {
    trigger("C2VM.TLE", "CallCancelMobilityHubSelection", "{}");
  }, []);
  
  const handleClearSelection = useCallback(() => {
    trigger("C2VM.TLE", "CallClearMobilityHubSelection", "{}");
  }, []);
  
  const handleCreateHub = useCallback((level: number) => {
    trigger("C2VM.TLE", "CallCreateMobilityHub", JSON.stringify({ level }));
  }, []);
  
  const handleRemoveHub = useCallback(() => {
    trigger("C2VM.TLE", "CallRemoveMobilityHub", "{}");
  }, []);
  
  // === HELPERS ===
  
  const getEntityTypeIcon = (type: string): string => {
    switch (type) {
      case 'transit': return '[T]';
      case 'parking': return '[P]';
      default: return '[?]';
    }
  };
  
  const getEntityTypeName = (type: string): string => {
    switch (type) {
      case 'transit': return t('MH_TransitStop', 'Transit Stop');
      case 'parking': return t('MH_ParkingBuilding', 'Parking');
      default: return t('MH_Unknown', 'Unknown');
    }
  };

  const getLevelName = (level: number): string => {
    switch (level) {
      case 1: return t('MH_LevelBasic', 'Basic');
      case 2: return t('MH_LevelStandard', 'Standard');
      case 3: return t('MH_LevelPremium', 'Premium');
      default: return `Level ${level}`;
    }
  };

  const getLevelIcon = (level: number): string => {
    switch (level) {
      case 1: return '*';
      case 2: return '**';
      case 3: return '***';
      default: return '*';
    }
  };
  
  if (!data) return null;
  
  const hasSelection = data.selectedEntity > 0;
  const isSelecting = data.isSelectionMode;
  
  return (
    <PanelContainer>
      {/* HEADER */}
      <PanelHeader>
        <PanelTitle>
          <TitleIcon>[M]</TitleIcon>
          {t('MH_Title', 'Mobility Hub')}
        </PanelTitle>
        <CloseButton onClick={onClose}>{'\u00D7'}</CloseButton>
      </PanelHeader>
      
      {/* TAB BAR */}
      <TabBar>
        <Tab $active={activeTab === 'select'} onClick={() => setActiveTab('select')}>
          {'>'} {t('MH_TabSelect', 'Select')}
        </Tab>
        <Tab $active={activeTab === 'overview'} onClick={() => setActiveTab('overview')}>
          {'#'} {t('MH_TabOverview', 'Overview')}
        </Tab>
        <Tab $active={activeTab === 'zones'} onClick={() => setActiveTab('zones')}>
          {'[Z]'} {t('MH_TabZones', 'Zones')}
        </Tab>
      </TabBar>
      
      <ContentArea>
        {/* STATS - immer sichtbar */}
        <StatsRow>
          <StatBox $color={MOBILITY_BLUE}>
            <StatValue>{data.totalHubs}</StatValue>
            <StatLabel>{t('MH_Hubs', 'Hubs')}</StatLabel>
          </StatBox>
          <StatBox $color={SUCCESS_GREEN}>
            <StatValue>{data.totalParkAndRide}</StatValue>
            <StatLabel>{t('MH_ParkRide', 'P+R')}</StatLabel>
          </StatBox>
          <StatBox $color={WARNING_ORANGE}>
            <StatValue>{data.estimatedCarTripsPrevented}</StatValue>
            <StatLabel>{t('MH_CarsPrev', 'Cars Prev.')}</StatLabel>
          </StatBox>
        </StatsRow>

        {activeTab === 'select' && (
          <Section>
            {/* SELECTION MODE ACTIVE */}
            {isSelecting && (
              <SelectionCard $active>
                <SelectionHeader>
                  <SelectionIcon>{'~'}</SelectionIcon>
                  <SelectionTitle>{t('MH_SelectionActive', 'Selection Active')}</SelectionTitle>
                </SelectionHeader>
                <SelectionHint>
                  {t('MH_SelectionHint', 'Click on a transit stop (bus, tram, train, metro) or parking building in the game.')}
                </SelectionHint>
                <Button $variant="danger" onClick={handleCancelSelection}>
                  {'\u00D7'} {t('MH_Cancel', 'Cancel')}
                </Button>
              </SelectionCard>
            )}
            
            {/* NO SELECTION */}
            {!isSelecting && !hasSelection && (
              <SelectionCard>
                <SelectionHeader>
                  <SelectionIcon>{'>'}</SelectionIcon>
                  <SelectionTitle>{t('MH_SelectEntity', 'Select Entity')}</SelectionTitle>
                </SelectionHeader>
                <SelectionHint>
                  {t('MH_SelectHint', 'Select a transit stop or parking building to create a Mobility Hub.')}
                </SelectionHint>
                <Button $variant="primary" onClick={handleStartSelection}>
                  {'>'} {t('MH_StartSelection', 'Select Transit Stop')}
                </Button>
              </SelectionCard>
            )}
            
            {/* HAS SELECTION */}
            {!isSelecting && hasSelection && (
              <SelectionCard>
                <SelectionHeader>
                  <SelectionIcon>{getEntityTypeIcon(data.selectedEntityType)}</SelectionIcon>
                  <SelectionTitle>{getEntityTypeName(data.selectedEntityType)}</SelectionTitle>
                  <EntityBadge $type={data.selectedEntityType as 'transit' | 'parking'}>
                    #{data.selectedEntity}
                  </EntityBadge>
                </SelectionHeader>
                
                <EntityInfo>
                  <EntityRow>
                    <EntityLabel>{t('MH_Type', 'Type')}</EntityLabel>
                    <EntityValue>{getEntityTypeName(data.selectedEntityType)}</EntityValue>
                  </EntityRow>
                  {data.isAlreadyHub && (
                    <>
                      <EntityRow>
                        <EntityLabel>{t('MH_HubLevel', 'Hub Level')}</EntityLabel>
                        <EntityValue>{getLevelIcon(data.hubLevel)} {getLevelName(data.hubLevel)}</EntityValue>
                      </EntityRow>
                      <EntityRow>
                        <EntityLabel>{t('MH_DailyPassengers', 'Daily Passengers')}</EntityLabel>
                        <EntityValue>{data.hubDailyPassengers.toLocaleString()}</EntityValue>
                      </EntityRow>
                    </>
                  )}
                  {data.isAlreadyParkAndRide && (
                    <>
                      <EntityRow>
                        <EntityLabel>{t('MH_Capacity', 'Capacity')}</EntityLabel>
                        <EntityValue>{data.prOccupancy} / {data.prCapacity}</EntityValue>
                      </EntityRow>
                      <EntityRow>
                        <EntityLabel>{t('MH_DailyUsers', 'Daily Users')}</EntityLabel>
                        <EntityValue>{data.prDailyUsers.toLocaleString()}</EntityValue>
                      </EntityRow>
                    </>
                  )}
                </EntityInfo>
                
                {/* CREATE HUB */}
                {!data.isAlreadyHub && data.isValidTransitStop && (
                  <>
                    <SectionTitle>{t('MH_CreateHub', 'Create Hub')}</SectionTitle>
                    <LevelSelector>
                      {[1, 2, 3].map(level => (
                        <LevelButton 
                          key={level}
                          $selected={selectedLevel === level}
                          onClick={() => setSelectedLevel(level)}
                        >
                          <LevelIcon>{getLevelIcon(level)}</LevelIcon>
                          <LevelName $selected={selectedLevel === level}>
                            {getLevelName(level)}
                          </LevelName>
                        </LevelButton>
                      ))}
                    </LevelSelector>
                    <ButtonGroup style={{ marginTop: '12rem' }}>
                      <Button $variant="success" onClick={() => handleCreateHub(selectedLevel)}>
                        {'\u2714'} {t('MH_Create', 'Create Hub')}
                      </Button>
                    </ButtonGroup>
                  </>
                )}
                
                {/* MANAGE HUB */}
                {data.isAlreadyHub && (
                  <ButtonGroup>
                    <Button $variant="danger" onClick={handleRemoveHub}>
                      {'\u00D7'} {t('MH_Remove', 'Remove Hub')}
                    </Button>
                  </ButtonGroup>
                )}
                
                <Button $variant="ghost" onClick={handleClearSelection} style={{ marginTop: '12rem' }}>
                  {'\u2190'} {t('MH_SelectOther', 'Select Different Entity')}
                </Button>
              </SelectionCard>
            )}
          </Section>
        )}

        {activeTab === 'overview' && (
          <Section>
            {/* V345: HUB LIST */}
            {data.hubList && data.hubList.length > 0 ? (
              <>
                <SectionTitle>{t('MH_YourHubs', 'Your Hubs')} ({data.hubList.length})</SectionTitle>
                <HubListContainer>
                  {data.hubList.map((hub) => {
                    // Calculate P+R occupancy percentage
                    const occupancyPercent = hub.parkingCapacity > 0 
                      ? Math.round((hub.parkingOccupancy / hub.parkingCapacity) * 100) 
                      : 0;
                    
                    // Color based on occupancy
                    const occupancyColor = occupancyPercent > 90 
                      ? DANGER_RED 
                      : occupancyPercent > 70 
                        ? WARNING_ORANGE 
                        : SUCCESS_GREEN;
                    
                    // Format peak hour
                    const peakHourStr = hub.peakHour > 0 
                      ? `${Math.floor(hub.peakHour)}:${String(Math.round((hub.peakHour % 1) * 60)).padStart(2, '0')}`
                      : '--:--';
                    
                    return (
                      <HubCard key={hub.entity}>
                        <HubCardHeader>
                          <HubName>
                            <HubLevel>{getLevelIcon(hub.level)}</HubLevel>
                            {hub.prefabName.replace(/^CC\d+[A-Z]?_/, '')}
                          </HubName>
                          <HubEntityId>#{hub.entity}</HubEntityId>
                        </HubCardHeader>
                        
                        <HubStatsRow>
                          <HubStat>
                            <HubStatLabel>{t('MH_Today', 'Today')}</HubStatLabel>
                            <HubStatValue>{hub.dailyPassengers.toLocaleString()} Pax</HubStatValue>
                          </HubStat>
                          <HubStat>
                            <HubStatLabel>{t('MH_Total', 'Total')}</HubStatLabel>
                            <HubStatValue>{hub.totalPassengers.toLocaleString()}</HubStatValue>
                          </HubStat>
                          <HubStat>
                            <HubStatLabel>{t('MH_Peak', 'Peak')}</HubStatLabel>
                            <HubStatValue>{peakHourStr}</HubStatValue>
                          </HubStat>
                        </HubStatsRow>
                        
                        {/* P+R Progress Bar */}
                        {hub.connectedParkings > 0 && (
                          <ProgressBarContainer>
                            <ProgressBarLabel>
                              <span>P+R {t('MH_Occupancy', 'Occupancy')} ({hub.connectedParkings} {t('MH_Connected', 'connected')})</span>
                              <span style={{ color: occupancyColor }}>{occupancyPercent}%</span>
                            </ProgressBarLabel>
                            <ProgressBarOuter>
                              <ProgressBarInner $percentage={occupancyPercent} $color={occupancyColor} />
                            </ProgressBarOuter>
                            <ProgressBarLabel style={{ marginTop: '4rem' }}>
                              <span style={{ color: 'var(--textColorDim)' }}>{hub.parkingOccupancy} / {hub.parkingCapacity}</span>
                            </ProgressBarLabel>
                          </ProgressBarContainer>
                        )}
                        
                        {/* Cars Prevented */}
                        {hub.estimatedCarsPrevented > 0 && (
                          <CarsPrevented>
                            <CarsPreventedIcon>{'\u2713'}</CarsPreventedIcon>
                            ~{hub.estimatedCarsPrevented} {t('MH_CarsPrevented', 'car trips prevented')}
                          </CarsPrevented>
                        )}
                        
                        <HubSelectButton onClick={() => {
                          // TODO V346: Jump to hub location / select hub
                          trigger("C2VM.TLE", "CallSelectMobilityHub", JSON.stringify({ entity: hub.entity }));
                        }}>
                          {t('MH_ViewHub', 'View Hub')}
                        </HubSelectButton>
                      </HubCard>
                    );
                  })}
                </HubListContainer>
              </>
            ) : (
              /* Empty state */
              <EmptyHubList>
                <EmptyIcon>[M]</EmptyIcon>
                <EmptyText>
                  {t('MH_NoHubs', 'No Mobility Hubs created yet.')}<br/>
                  {t('MH_GoToSelect', 'Switch to "Selection" tab to create your first hub!')}
                </EmptyText>
              </EmptyHubList>
            )}
            
            {/* INSTRUCTIONS (below hub list) */}
            {data.hubList && data.hubList.length > 0 && (
              <>
                <SectionTitle style={{ marginTop: '16rem' }}>{t('MH_HowItWorks', 'How it Works')}</SectionTitle>
                <InstructionList>
                  <InstructionStep>
                    <StepNumber>1</StepNumber>
                    <StepText>{t('MH_Step1', 'Select a transit stop in the game')}</StepText>
                  </InstructionStep>
                  <InstructionStep>
                    <StepNumber>2</StepNumber>
                    <StepText>{t('MH_Step2', 'Create a hub with your desired level')}</StepText>
                  </InstructionStep>
                  <InstructionStep>
                    <StepNumber>3</StepNumber>
                    <StepText>{t('MH_Step3', 'Nearby parking is automatically connected as P+R')}</StepText>
                  </InstructionStep>
                </InstructionList>
              </>
            )}
          </Section>
        )}

        {/* V350: ZONES TAB */}
        {activeTab === 'zones' && (
          <Section>
            {/* Zone Drawing Active */}
            {data.isDrawingZone ? (
              <SelectionCard $active>
                <SelectionHeader>
                  <SelectionIcon>{'[Z]'}</SelectionIcon>
                  <SelectionTitle>{t('MH_ZoneDrawing', 'Drawing Zone')}</SelectionTitle>
                </SelectionHeader>
                <SelectionHint>
                  {t('MH_ZoneDrawingHint', 'Click on the map to add points. Click on the green point to close the zone.')}
                </SelectionHint>
                <EntityInfo>
                  <EntityRow>
                    <EntityLabel>{t('MH_Points', 'Points')}</EntityLabel>
                    <EntityValue>{data.zonePointCount} / {data.maxZonePoints}</EntityValue>
                  </EntityRow>
                  <EntityRow>
                    <EntityLabel>{t('MH_MinPoints', 'Min. Required')}</EntityLabel>
                    <EntityValue>{data.minZonePoints}</EntityValue>
                  </EntityRow>
                </EntityInfo>
                <Button $variant="danger" onClick={() => trigger("C2VM.TLE", "CallCancelZoneDrawing", "")}>
                  {'\u00D7'} {t('MH_CancelDrawing', 'Cancel Drawing')}
                </Button>
              </SelectionCard>
            ) : (
              <>
                {/* Zone Creation - nur wenn Hub ausgewählt */}
                {data.isAlreadyHub ? (
                  <SelectionCard>
                    <SelectionHeader>
                      <SelectionIcon>{'[+]'}</SelectionIcon>
                      <SelectionTitle>{t('MH_CreateZone', 'Create P+R Zone')}</SelectionTitle>
                    </SelectionHeader>
                    <SelectionHint>
                      {t('MH_CreateZoneHint', 'Draw a zone on the map to define the P+R area for this hub. All parking buildings inside the zone will be automatically connected.')}
                    </SelectionHint>
                    <Button 
                      $variant="primary" 
                      onClick={() => trigger("C2VM.TLE", "CallStartZoneDrawing", JSON.stringify({ hubEntity: data.selectedEntity }))}
                    >
                      {'[Z]'} {t('MH_StartZoneDrawing', 'Draw Zone on Map')}
                    </Button>
                  </SelectionCard>
                ) : (
                  /* No Hub Selected */
                  <SelectionCard>
                    <SelectionHeader>
                      <SelectionIcon>{'!'}</SelectionIcon>
                      <SelectionTitle>{t('MH_NoHubSelected', 'No Hub Selected')}</SelectionTitle>
                    </SelectionHeader>
                    <SelectionHint>
                      {t('MH_SelectHubFirst', 'Please select a Mobility Hub first (in the "Select" tab), then come back here to create P+R zones.')}
                    </SelectionHint>
                    <Button $variant="ghost" onClick={() => setActiveTab('select')}>
                      {'>'} {t('MH_GoToSelect', 'Go to Selection')}
                    </Button>
                  </SelectionCard>
                )}
                
                {/* Zone Instructions */}
                <SectionTitle style={{ marginTop: '16rem' }}>{t('MH_ZoneInfo', 'About P+R Zones')}</SectionTitle>
                <InstructionList>
                  <InstructionStep>
                    <StepNumber>1</StepNumber>
                    <StepText>{t('MH_Zone1', 'Select a hub, then click "Draw Zone on Map"')}</StepText>
                  </InstructionStep>
                  <InstructionStep>
                    <StepNumber>2</StepNumber>
                    <StepText>{t('MH_Zone2', 'Click points on the map to draw a polygon (min 3 points)')}</StepText>
                  </InstructionStep>
                  <InstructionStep>
                    <StepNumber>3</StepNumber>
                    <StepText>{t('MH_Zone3', 'Click the green starting point to close the zone')}</StepText>
                  </InstructionStep>
                  <InstructionStep>
                    <StepNumber>4</StepNumber>
                    <StepText>{t('MH_Zone4', 'All parking in the zone connects automatically to the hub')}</StepText>
                  </InstructionStep>
                </InstructionList>
              </>
            )}
          </Section>
        )}
      </ContentArea>
    </PanelContainer>
  );
};

export default MobilityHubPanel;
