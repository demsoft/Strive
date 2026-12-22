import { Box, Typography } from '@mui/material';
import React, { useContext } from 'react';
import wordmark from 'src/assets/images/logo-gosmeet.png';
import ringMark from 'src/assets/images/mark-gosmeet.png';
import { brandName, isArena, isGbedu } from 'src/brand-id';
import { PartnerBrandContext } from 'src/features/hrm-call/MeetingPortalContext';
import { brand } from 'src/theme';

/** The width of the word mark of GOS Meet for each pixel of height (the picture is 720 by 134) */
const WORDMARK_RATIO = 720 / 134;

type Props = {
   size?: number;
   /** show the word mark next to the logo mark */
   showName?: boolean;
};

/**
 * The logo of the brand. GOS Meet has its own artwork (the word mark, or its three colour ring where there is no room
 * for the name); Gbedu (sound waves) and Arena (a ball) are a gradient tile with their name next to it.
 */
export default function BrandLogo({ size = 32, showName = true }: Props) {
   // A partner's meeting (Well Palm) carries the partner's own logo and name instead of GOS Meet's.
   const partner = useContext(PartnerBrandContext);
   if (partner) {
      return (
         <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.25 }}>
            <Box
               sx={{
                  width: size, height: size, flexShrink: 0, borderRadius: `${Math.round(size * 0.28)}px`,
                  bgcolor: '#F5F3EE', display: 'flex', alignItems: 'center', justifyContent: 'center',
               }}
            >
               <Box
                  component="img"
                  src={partner.logoUrl}
                  alt={partner.name}
                  sx={{ display: 'block', width: '80%', height: '80%', objectFit: 'contain' }}
               />
            </Box>
            {showName && partner.name && (
               <Typography variant="h6" component="span" sx={{ fontWeight: 700, whiteSpace: 'nowrap', fontSize: size * 0.6 }}>
                  {partner.name}
               </Typography>
            )}
         </Box>
      );
   }

   // the main brand: neither of the creator platforms
   if (!isGbedu) {
      const height = showName ? Math.round(size * 0.9) : size;
      const width = showName ? Math.round(height * WORDMARK_RATIO) : height;
      // both sides are set: in a column layout a picture without a width is stretched across the page
      return (
         <Box
            component="img"
            src={showName ? wordmark : ringMark}
            alt={brandName}
            sx={{ display: 'block', flexShrink: 0, width: `${width}px`, height: `${height}px`, objectFit: 'contain' }}
         />
      );
   }

   return (
      <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.25 }}>
         <svg width={size} height={size} viewBox="0 0 32 32" role="img" aria-label={brandName}>
            <defs>
               <linearGradient id="brand-gradient" x1="0" y1="0" x2="1" y2="1">
                  <stop offset="0" stopColor={brand.violet} />
                  <stop offset="1" stopColor={brand.cyan} />
               </linearGradient>
            </defs>
            <rect width="32" height="32" rx="9" fill="url(#brand-gradient)" />
            {isArena ? (
               <>
                  <circle cx="16" cy="16" r="9" fill="none" stroke="#fff" strokeWidth="2.2" />
                  <path
                     d="M16 11.2l3.7 2.7-1.4 4.4h-4.6l-1.4-4.4zM16 11.2V7.2M19.7 13.9l3.8-1.2M18.3 18.3l2.4 3.2M13.7 18.3l-2.4 3.2M12.3 13.9l-3.8-1.2"
                     fill="none"
                     stroke="#fff"
                     strokeWidth="1.8"
                     strokeLinecap="round"
                     strokeLinejoin="round"
                  />
               </>
            ) : (
               <>
                  <circle cx="16" cy="16" r="3" fill="#fff" />
                  <path
                     d="M10.6 10.6a7.6 7.6 0 0 0 0 10.8M21.4 10.6a7.6 7.6 0 0 1 0 10.8"
                     fill="none"
                     stroke="#fff"
                     strokeWidth="2.2"
                     strokeLinecap="round"
                  />
                  <path
                     d="M6.8 6.8a13 13 0 0 0 0 18.4M25.2 6.8a13 13 0 0 1 0 18.4"
                     fill="none"
                     stroke="#fff"
                     strokeOpacity=".6"
                     strokeWidth="2.2"
                     strokeLinecap="round"
                  />
               </>
            )}
         </svg>
         {showName && (
            <Typography
               variant="h6"
               component="span"
               sx={{ fontWeight: 800, letterSpacing: '-0.02em', whiteSpace: 'nowrap' }}
            >
               {brandName}
            </Typography>
         )}
      </Box>
   );
}
