import React, { act } from 'react';
import { createRoot, Root } from 'react-dom/client';
import { afterEach, beforeEach, expect, test } from 'vitest';
import BrandLogo from 'src/components/BrandLogo';
import { PartnerBrandContext } from 'src/features/hrm-call/MeetingPortalContext';

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let host: HTMLDivElement;
let root: Root;
beforeEach(() => {
   host = document.createElement('div');
   document.body.appendChild(host);
   root = createRoot(host);
});
afterEach(() => {
   act(() => root.unmount());
   host.remove();
});

const wellPalm = { name: 'Well Palm', logoUrl: 'https://cdn.test/well-palm.png' };

test('outside a partner meeting the GOS Meet logo stays', () => {
   act(() => root.render(<BrandLogo size={28} />));
   expect(host.querySelector('img[alt="Well Palm"]')).toBeNull();
   expect(host.textContent).not.toContain('Well Palm');
});

test("a partner's meeting shows the partner's logo and name", () => {
   act(() =>
      root.render(
         <PartnerBrandContext.Provider value={wellPalm}>
            <BrandLogo size={28} />
         </PartnerBrandContext.Provider>,
      ),
   );
   expect(host.querySelector('img[alt="Well Palm"]')?.getAttribute('src')).toBe(wellPalm.logoUrl);
   expect(host.textContent).toContain('Well Palm');
});

test('where there is no room for the name, only the logo', () => {
   act(() =>
      root.render(
         <PartnerBrandContext.Provider value={wellPalm}>
            <BrandLogo size={48} showName={false} />
         </PartnerBrandContext.Provider>,
      ),
   );
   expect(host.querySelector('img[alt="Well Palm"]')).not.toBeNull();
   expect(host.textContent).not.toContain('Well Palm');
});
