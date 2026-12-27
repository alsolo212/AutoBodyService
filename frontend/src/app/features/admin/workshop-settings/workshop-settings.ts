import { t } from '../../../core/i18n/locale';
import { Component, DestroyRef, HostListener, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { LandingSettings } from '../landing-settings/landing-settings';
import { PricesEditor } from '../prices/prices-editor';
import { WorkshopContacts } from '../prices/workshop-contacts';
import { ScheduleSettings } from '../schedule-settings/schedule-settings';
import { WorkplaceSettings } from '../workplace-settings/workplace-settings';

type SettingsTab = 'contacts' | 'prices' | 'workplaces' | 'schedule' | 'landing';
@Component({ selector: 'app-workshop-settings', imports: [PricesEditor, WorkshopContacts, ScheduleSettings, WorkplaceSettings, LandingSettings], templateUrl: './workshop-settings.html', styleUrl: './workshop-settings.scss' })
export class WorkshopSettings {
  protected readonly t = t;
  private readonly contacts = viewChild(WorkshopContacts);
  private readonly prices = viewChild(PricesEditor);
  private readonly workplaces = viewChild(WorkplaceSettings);
  private readonly schedule = viewChild(ScheduleSettings);
  protected readonly landing = viewChild(LandingSettings);
  readonly tab = signal<SettingsTab>('contacts');
  readonly visited = signal<ReadonlySet<SettingsTab>>(new Set());
  readonly guardMessage = signal('');
  constructor() {
    inject(ActivatedRoute).queryParamMap.pipe(takeUntilDestroyed(inject(DestroyRef))).subscribe(params => {
      const value = params.get('tab');
      this.setTab(value === 'contacts' || value === 'prices' || value === 'workplaces' || value === 'schedule' || value === 'landing' ? value : 'contacts');
    });
  }
  setTab(tab: SettingsTab) {
    if (tab !== this.tab() && this.busy()) return;
    this.visited.update(previous => new Set([...previous, tab])); this.tab.set(tab); this.guardMessage.set('');
  }
  busy() { return !!(this.contacts()?.saving() || this.prices()?.saving() || this.workplaces()?.saving() || this.schedule()?.saving() || this.landing()?.saving()); }
  hasUnsavedChanges() {
    return !!(this.contacts()?.form.dirty || this.prices()?.form.dirty || this.workplaces()?.hasUnsavedChanges() || this.schedule()?.hasUnsavedChanges() || this.landing()?.hasUnsavedChanges());
  }
  canLeave() {
    if (this.busy()) {
      this.guardMessage.set(t('Зачекайте завершення збереження перед переходом.')); return false;
    }
    return !this.hasUnsavedChanges() || window.confirm(t('Є незбережені зміни налаштувань. Залишити сторінку без збереження?'));
  }
  @HostListener('window:beforeunload', ['$event'])
  beforeUnload(event: BeforeUnloadEvent) {
    if (this.hasUnsavedChanges() || this.busy()) {
      event.preventDefault(); event.returnValue = '';
    }
  }
}
