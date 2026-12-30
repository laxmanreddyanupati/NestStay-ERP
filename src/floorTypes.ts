export type BedStatus = "Available" | "Occupied" | "Reserved" | "Maintenance" | "Inactive";

export interface PlanBed {
  number: number;
  status: BedStatus;
  note: string;
  residentId: number | null;
  residentName: string | null;
}

export interface PlanRoom {
  id: number;
  propertyId: number;
  property: string;
  number: string;
  floor: number;
  capacity: number;
  rent: number;
  isAc: boolean;
  side: "Auto" | "North" | "South";
  position: number;
  layout: "Auto" | "Rows" | "Paired";
  amenities: string;
  photos: string[];
  beds: PlanBed[];
}

export interface FloorData {
  properties: { id: number; name: string; location: string }[];
  rooms: PlanRoom[];
  activeResidents: number;
  expectedRent: number;
  outstanding: number;
}

export interface FloorProps {
  data: FloorData;
  owner: boolean;
  refresh: () => void;
  go: (page: string, add?: boolean) => void;
}

export interface PanelProps extends FloorProps {
  room?: PlanRoom;
  bed?: PlanBed;
  propertyId: number;
  floor: number;
  close: () => void;
}
