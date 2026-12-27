import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { switchMap } from 'rxjs';
import { Language } from './i18n/locale';

export interface OwnProfile { name: string; phone: string; language?: Language; }

@Injectable({ providedIn: 'root' })
export class ProfileService {
  private readonly http = inject(HttpClient);
  get() { return this.http.get<OwnProfile>('/api/profile'); }
  updateLanguage(language: Language) {
    return this.http.get<void>('/api/auth/antiforgery').pipe(
      switchMap(() => this.http.put<void>('/api/profile/language', { language })),
    );
  }

  updateName(name: string) {
    return this.http.get<void>('/api/auth/antiforgery').pipe(
      switchMap(() => this.http.patch<void>('/api/profile', { name })),
    );
  }
}
