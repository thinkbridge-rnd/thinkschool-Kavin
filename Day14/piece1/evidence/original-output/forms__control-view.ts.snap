import { Signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { AbstractControl, ValidationErrors } from '@angular/forms';
import { map } from 'rxjs';

export interface ControlView {
  readonly value: string;
  readonly touched: boolean;
  readonly errors: ValidationErrors | null;
}

// Reading control.value, control.touched or control.errors inside computed() creates NO
// dependency: they are plain properties, not signals. Under zoneless change detection the view
// would never update. control.events emits on every value, status and touched change, so this
// turns the control's state into a real signal. Call it in an injection context (a field
// initializer); toSignal unsubscribes when the component is destroyed.
export function controlView(control: AbstractControl<string>): Signal<ControlView> {
  const read = (): ControlView => ({
    value: control.value,
    touched: control.touched,
    errors: control.errors,
  });
  return toSignal(control.events.pipe(map(read)), { initialValue: read() });
}
