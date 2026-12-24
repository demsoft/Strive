import React, { ComponentProps, lazy, Suspense } from 'react';

// The drawing library is a third of what a call would otherwise download: it is fetched when a whiteboard is opened.
const RenderWhiteboard = lazy(() => import('./RenderWhiteboard'));

export default function LazyRenderWhiteboard(props: ComponentProps<typeof RenderWhiteboard>) {
   return (
      <Suspense fallback={null}>
         <RenderWhiteboard {...props} />
      </Suspense>
   );
}
