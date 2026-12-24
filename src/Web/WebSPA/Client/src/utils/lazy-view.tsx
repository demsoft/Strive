import React, { ComponentType, lazy, Suspense } from 'react';

/**
 * A view that is fetched when it is first shown. For the parts of a call that most calls never open (poll charts, the
 * whiteboard): they stay out of what a person downloads to join.
 */
export default function lazyView<P extends object>(load: () => Promise<{ default: ComponentType<P> }>): ComponentType<P> {
   const View = lazy(load) as unknown as ComponentType<P>;
   return function LazyView(props: P) {
      return (
         <Suspense fallback={null}>
            <View {...props} />
         </Suspense>
      );
   };
}
