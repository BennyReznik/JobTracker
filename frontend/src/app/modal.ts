import { Directive, ElementRef, OnDestroy, OnInit, inject, output } from '@angular/core';

/**
 * Makes an element behave like a window over the page for the keyboard and screen readers: it takes the focus when
 * it opens, keeps Tab inside, asks to close on Escape, and gives the focus back when it's gone.
 */
@Directive({
  selector: '[appModal]',
  host: {
    role: 'dialog',
    'aria-modal': 'true',
    tabindex: '-1',
    '(keydown.tab)': 'keepInside($event)',
    '(keydown.shift.tab)': 'keepInside($event)',
    '(document:keydown.escape)': 'dismiss.emit()',
  },
})
export class Modal implements OnInit, OnDestroy {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private before: Element | null = null;

  /** Escape was pressed. */
  readonly dismiss = output<void>();

  ngOnInit(): void {
    this.before = document.activeElement;
    // Once it's in the page.
    setTimeout(() => this.element.focus({ preventScroll: true }));
  }

  ngOnDestroy(): void {
    if (this.before instanceof HTMLElement && this.before.isConnected) this.before.focus({ preventScroll: true });
  }

  keepInside(event: Event): void {
    const stops = [...this.element.querySelectorAll<HTMLElement>('a[href], button, input, select, textarea, summary')].filter(
      (e) => !e.matches(':disabled') && !e.hidden,
    );
    if (!stops.length) return;
    const back = (event as KeyboardEvent).shiftKey;
    const at = document.activeElement;
    const edge = back ? stops[0] : stops[stops.length - 1];
    if (at === edge || (back && at === this.element)) {
      event.preventDefault();
      (back ? stops[stops.length - 1] : stops[0]).focus();
    }
  }
}
