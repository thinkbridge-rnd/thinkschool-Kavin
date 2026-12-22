import { Component, ElementRef, Injector, afterNextRender, computed, effect, inject, input, output, signal, viewChild } from '@angular/core';
import { QuoteCreate } from './quote-create';
import { QuoteCreateSignal } from './quote-create-signal';
import { Quote } from './quote.model';

export type FormVersion = 'reactive' | 'signal';

const VERSION_LABEL: Readonly<Record<FormVersion, string>> = {
  reactive: 'Reactive Forms',
  signal: 'Signal Forms (preview)',
};

// Renders ONE create-quote form: the Reactive Forms version (default) or the Signal Forms preview.
// Switching destroys the other form, so it is blocked while a request is open and asks before it
// throws away text the user typed.
@Component({
  selector: 'app-quote-create-host',
  imports: [QuoteCreate, QuoteCreateSignal],
  templateUrl: './quote-create-host.html',
  styleUrl: './quote-create-host.css',
})
export class QuoteCreateHost {
  private readonly injector = inject(Injector);

  readonly listedQuotes = input<readonly Quote[] | null>(null);
  readonly created = output<Quote>();

  readonly versions: readonly { value: FormVersion; label: string }[] = [
    { value: 'reactive', label: VERSION_LABEL.reactive },
    { value: 'signal', label: VERSION_LABEL.signal },
  ];
  readonly version = signal<FormVersion>('reactive');
  // The version the user asked for while a draft is waiting for a discard decision.
  readonly pendingVersion = signal<FormVersion | null>(null);
  readonly announcement = signal('');
  readonly pendingLabel = computed(() => {
    const pending = this.pendingVersion();
    return pending === null ? '' : VERSION_LABEL[pending];
  });

  private readonly reactiveForm = viewChild(QuoteCreate);
  private readonly signalForm = viewChild(QuoteCreateSignal);
  private readonly keepButton = viewChild<ElementRef<HTMLButtonElement>>('keep');
  private readonly versionInputs = viewChild<ElementRef<HTMLElement>>('versionGroup');

  readonly busy = computed(
    () => (this.reactiveForm()?.submitting() ?? false) || (this.signalForm()?.submitting() ?? false),
  );
  private readonly hasDraft = computed(
    () => (this.reactiveForm()?.hasDraft() ?? false) || (this.signalForm()?.hasDraft() ?? false),
  );

  constructor() {
    // The prompt only exists to protect typed text. When the draft is gone (a successful create or
    // Cancel resets the form), the prompt is obsolete: remove it and stay on the current version.
    effect(() => {
      if (this.pendingVersion() !== null && !this.hasDraft()) {
        this.pendingVersion.set(null);
      }
    });
  }

  onChoose(requested: FormVersion): void {
    if (requested === this.version()) {
      return;
    }
    if (this.busy()) {
      this.restoreCheckedRadio();
      return;
    }
    if (this.hasDraft()) {
      // A clicked radio is already checked in the DOM. Put the checked state back on the version
      // that is on screen until the user decides, so the group never shows a different one.
      this.restoreCheckedRadio();
      this.pendingVersion.set(requested);
      afterNextRender(() => this.keepButton()?.nativeElement.focus(), { injector: this.injector });
      return;
    }
    this.switchTo(requested);
  }

  discardAndSwitch(): void {
    const pending = this.pendingVersion();
    if (pending !== null && !this.busy()) {
      this.switchTo(pending);
    }
  }

  keepEditing(): void {
    this.pendingVersion.set(null);
    this.focusCurrentRadio();
  }

  private switchTo(version: FormVersion): void {
    this.pendingVersion.set(null);
    this.version.set(version);
    this.announcement.set(`Showing the ${VERSION_LABEL[version]} form.`);
    this.focusCurrentRadio();
  }

  private restoreCheckedRadio(): void {
    const current = this.versionInputs()?.nativeElement.querySelector<HTMLInputElement>(
      `input[value="${this.version()}"]`,
    );
    if (current) {
      current.checked = true;
    }
  }

  private focusCurrentRadio(): void {
    afterNextRender(
      () => {
        const checked = this.versionInputs()?.nativeElement.querySelector<HTMLInputElement>('input:checked');
        checked?.focus();
      },
      { injector: this.injector },
    );
  }
}
