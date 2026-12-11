import React, { act } from 'react';
import { createRoot } from 'react-dom/client';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const user = vi.hoisted(() => ({ role: undefined as string | undefined }));

vi.mock('react-i18next', () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
vi.mock('react-oidc-context', () => ({ useAuth: () => ({ signoutRedirect: vi.fn() }) }));
vi.mock('src/features/auth/useUser', () => ({ default: () => ({ profile: { name: 'Ada', role: user.role } }) }));

import UserMenu from './UserMenu';

let container: HTMLDivElement;
let root: ReturnType<typeof createRoot> | null = null;
beforeEach(() => {
   container = document.createElement('div');
   document.body.appendChild(container);
});
afterEach(async () => {
   await act(async () => root?.unmount());
   root = null;
   container.remove();
   document.body.innerHTML = '';
});

const openMenu = async () => {
   root = createRoot(container);
   await act(async () =>
      root!.render(
         <UserMenu
            showSettings={false}
            canManageRecordings={false}
            canCloseConference={false}
            onShowPermissions={vi.fn()}
            onShowRecordings={vi.fn()}
            onChangeConference={vi.fn()}
            onCloseConference={vi.fn()}
            onOpenSettings={vi.fn()}
         />,
      ),
   );
   await act(async () => (document.querySelector('#user-menu-button') as HTMLElement).click());
   return document.querySelector('#admin-overview-link') as HTMLAnchorElement | null;
};

test('the server overview opens as a page of its own, so that the meeting goes on', async () => {
   user.role = 'serveradmin';

   const link = await openMenu();

   expect(link?.getAttribute('href')).toBe('/admin');
   expect(link?.getAttribute('target')).toBe('_blank');
   expect(link?.getAttribute('rel')).toContain('noopener');
});

test('only server administrators get it', async () => {
   user.role = undefined;

   expect(await openMenu()).toBeNull();
});
