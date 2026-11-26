// Invented records for the theme prototypes. No real person, place or agency.
export interface PrototypeIncident {
  recordNumber: number;
  incidentNum: string;
  description: string;
  status: 'Draft' | 'Open' | 'Closed' | 'Archived' | 'Voided';
  occurred: string;
  arrests: number;
  lockedBy?: string;
  created: string;
}

export const incidents: PrototypeIncident[] = [
  {
    recordNumber: 1042,
    incidentNum: '2026-004512',
    description: 'Burglary of habitation, rear door forced',
    status: 'Draft',
    occurred: '26 Nov 13:40',
    arrests: 0,
    lockedBy: 'you',
    created: '26 Nov 14:02',
  },
  {
    recordNumber: 1041,
    incidentNum: '2026-004511',
    description: 'Theft from motor vehicle, laptop taken',
    status: 'Open',
    occurred: '26 Nov 11:15',
    arrests: 0,
    created: '26 Nov 12:31',
  },
  {
    recordNumber: 1040,
    incidentNum: '2026-004510',
    description: 'Assault, family violence, apartment complex',
    status: 'Open',
    occurred: '26 Nov 02:05',
    arrests: 1,
    lockedBy: 'D. Reyes',
    created: '26 Nov 03:12',
  },
  {
    recordNumber: 1039,
    incidentNum: '2026-004509',
    description: 'Criminal mischief to fence line',
    status: 'Closed',
    occurred: '25 Nov 22:48',
    arrests: 0,
    created: '25 Nov 23:20',
  },
  {
    recordNumber: 1038,
    incidentNum: '2026-004508',
    description: 'Driving while intoxicated, traffic stop',
    status: 'Closed',
    occurred: '25 Nov 21:10',
    arrests: 1,
    created: '25 Nov 21:55',
  },
  {
    recordNumber: 1037,
    incidentNum: '2026-004507',
    description: 'Found property, wallet turned in at front desk',
    status: 'Open',
    occurred: '25 Nov 16:30',
    arrests: 0,
    created: '25 Nov 16:42',
  },
  {
    recordNumber: 1036,
    incidentNum: '2026-004506',
    description: 'Shoplifting, retail loss prevention hold',
    status: 'Closed',
    occurred: '25 Nov 15:02',
    arrests: 1,
    created: '25 Nov 15:40',
  },
  {
    recordNumber: 1035,
    incidentNum: '2026-004505',
    description: 'Unauthorized use of a motor vehicle',
    status: 'Open',
    occurred: '25 Nov 09:20',
    arrests: 0,
    lockedBy: 'Sgt. A. Okafor',
    created: '25 Nov 10:05',
  },
  {
    recordNumber: 1034,
    incidentNum: '2026-004504',
    description: 'Duplicate entry of 2026-004503',
    status: 'Voided',
    occurred: '24 Nov 19:44',
    arrests: 0,
    created: '24 Nov 20:01',
  },
  {
    recordNumber: 1033,
    incidentNum: '2026-004503',
    description: 'Harassment by phone, ongoing',
    status: 'Open',
    occurred: '24 Nov 19:44',
    arrests: 0,
    created: '24 Nov 19:58',
  },
  {
    recordNumber: 1032,
    incidentNum: '2026-004502',
    description: 'Burglary of building, storage unit row C',
    status: 'Archived',
    occurred: '24 Nov 06:15',
    arrests: 2,
    created: '24 Nov 07:30',
  },
  {
    recordNumber: 1031,
    incidentNum: '2026-004501',
    description: 'Welfare check, elderly resident',
    status: 'Closed',
    occurred: '23 Nov 18:22',
    arrests: 0,
    created: '23 Nov 18:40',
  },
];

export const statusOptions = [
  { id: 'all', label: 'All statuses' },
  { id: 'Draft', label: 'Draft' },
  { id: 'Open', label: 'Open' },
  { id: 'Closed', label: 'Closed' },
  { id: 'Archived', label: 'Archived' },
];

export const agency = 'Demo Police Department';
export const user = { name: 'Off. Jordan Castillo', role: 'Officer · Patrol B shift', initials: 'JC' };
