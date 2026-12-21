import { Component, ElementRef, effect, input, output, viewChild } from '@angular/core';
import { DetailState } from './quote.model';

// Presentational: owns no request logic. The parent owns the detail state and cancellation.
@Component({
  selector: 'app-quote-detail-panel',
  templateUrl: './quote-detail-panel.html',
  styleUrl: './quote-detail-panel.css',
})
export class QuoteDetailPanel {
  readonly state = input.required<DetailState>();
  readonly closed = output<void>();
  readonly retry = output<void>();
  readonly refresh = output<void>();
  // True while a refresh is in flight. The button uses aria-disabled (not disabled) so a keyboard
  // user keeps focus on it; the parent ignores clicks while busy.
  readonly refreshing = input(false);

  private readonly panel = viewChild<ElementRef<HTMLElement>>('panel');

  constructor() {
    // Genuine DOM side effect: move focus into the panel when it opens.
    effect(() => this.panel()?.nativeElement.focus());
  }
}
