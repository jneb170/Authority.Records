// An intersection's second street (roadmap 1.12, D3): the parts of the first, without a number. Its length is LocationRules'.
import { z } from 'zod';
import { maxLength } from './rules';

export const crossStreetSection = {
  id: 'crossStreet',
  shape: {
    crossPreDirectionId: z.string(),
    crossStreetName: maxLength(200),
    crossStreetTypeId: z.string(),
    crossPostDirectionId: z.string(),
  },
  labels: {
    crossPreDirectionId: 'Cross pre-direction',
    crossStreetName: 'Cross street name',
    crossStreetTypeId: 'Cross street type',
    crossPostDirectionId: 'Cross post-direction',
  },
  serverFields: {
    crosspredirectionid: 'crossPreDirectionId',
    crossstreetname: 'crossStreetName',
    crossstreettypeid: 'crossStreetTypeId',
    crosspostdirectionid: 'crossPostDirectionId',
  },
} as const;
