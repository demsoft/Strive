import { createContext } from 'react';

/** Only populated from the server-validated redeemed HRM session. */
export const MeetingPortalContext = createContext<string | undefined>(undefined);

/**
 * True in a meeting of a partner application (not HRM): the partner admits people one by one, so there is no link to
 * pass on, and they come to talk, so camera and microphone start on.
 */
export const PartnerMeetingContext = createContext(false);

/**
 * The partner's own name and logo, shown where other meetings show the GOS Meet logo. Undefined in HRM meetings and in
 * partner meetings whose partner has no logo configured.
 */
export type PartnerBrand = { name: string; logoUrl: string };
export const PartnerBrandContext = createContext<PartnerBrand | undefined>(undefined);

/** True for a call placed now from HRM: the person already chose to call or answer, so they go straight in. */
export const InstantCallContext = createContext(false);
