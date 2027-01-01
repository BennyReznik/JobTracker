import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Modal } from './modal';

@Component({
  imports: [Modal],
  template: `
    <button id="opener">Open</button>
    @if (open()) {
      <section appModal (dismiss)="dismissed = dismissed + 1">
        <button id="first">First</button>
        <button id="off" disabled>Off</button>
        <button id="last">Last</button>
      </section>
    }
  `,
})
class Page {
  readonly open = signal(false);
  dismissed = 0;
}

describe('Modal', () => {
  function start() {
    const fixture = TestBed.createComponent(Page);
    const page = fixture.nativeElement as HTMLElement;
    document.body.append(page);
    fixture.detectChanges();
    const show = (open: boolean) => {
      fixture.componentInstance.open.set(open);
      fixture.detectChanges();
    };
    const press = (key: string, shiftKey = false) =>
      document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey, bubbles: true, cancelable: true }));
    return { page, show, press, component: fixture.componentInstance, focused: () => document.activeElement };
  }

  it('takes the focus, and gives it back when it closes', async () => {
    const { page, show, focused } = start();
    page.querySelector<HTMLElement>('#opener')!.focus();
    show(true);
    await vi.waitFor(() => expect(focused()).toBe(page.querySelector('section')));
    show(false);
    expect(focused()).toBe(page.querySelector('#opener'));
  });

  it('keeps Tab inside, both ways', async () => {
    const { page, show, press, focused } = start();
    show(true);
    await vi.waitFor(() => expect(focused()).toBe(page.querySelector('section')));
    press('Tab', true);
    expect(focused()).toBe(page.querySelector('#last'));
    press('Tab');
    expect(focused()).toBe(page.querySelector('#first'));
  });

  it('asks to close on Escape', () => {
    const { show, press, component } = start();
    show(true);
    press('Escape');
    expect(component.dismissed).toBe(1);
  });
});
