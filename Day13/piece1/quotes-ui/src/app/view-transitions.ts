import { ViewTransitionInfo } from '@angular/router';

// People who ask the OS for reduced motion get no view transition at all: the navigation still
// happens, just without any animation. The CSS in styles.css does the same as a second layer.
export function onViewTransitionCreated(info: ViewTransitionInfo): void {
  if (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) {
    info.transition.skipTransition();
  }
}
