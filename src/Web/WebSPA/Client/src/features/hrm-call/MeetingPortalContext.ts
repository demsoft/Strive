import { createContext } from 'react';

/** Only populated from the server-validated redeemed HRM session. */
export const MeetingPortalContext = createContext<string | undefined>(undefined);

/**
 * True in a meeting of a partner application (not HRM): the partner admits people one by one, so there is no link to
 * pass on, and they come to talk, so camera and microphone start on.
 */
export const PartnerMeetingContext = createContext(false);
