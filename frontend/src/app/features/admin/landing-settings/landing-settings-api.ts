import { HttpClient } from '@angular/common/http';
import { Service, inject } from '@angular/core';
import { map, switchMap } from 'rxjs';
import { API_BASE_URL } from '../../../core/api-config';
import { LandingContent, LandingPhotoData, PublicLandingContent } from '../../../core/landing';

export type LandingSection = keyof LandingContent;
export type LandingSettingsData = {
  [Section in LandingSection]: LandingContent[Section] & { version: number };
};

type PhotoPosition = Pick<LandingPhotoData, 'positionX' | 'positionY'>;
type LandingUpdate = {
  brand: Omit<LandingSettingsData['brand'], 'faviconUrl'>;
  hero: Omit<LandingSettingsData['hero'], 'photo'> & { photo: PhotoPosition };
  about: Omit<LandingSettingsData['about'], 'photo'> & { photo: PhotoPosition };
  contacts: { version: number; photo: PhotoPosition };
  footer: LandingSettingsData['footer'];
};

const settingsUrl = `${API_BASE_URL}/admin/landing`;

@Service()
export class LandingSettingsApi {
  private readonly http = inject(HttpClient);

  getSettings() {
    return this.http.get<LandingSettingsData>(settingsUrl);
  }

  getWeeklyHours() {
    return this.http.get<Pick<PublicLandingContent, 'weeklyHours'>>(`${API_BASE_URL}/public/landing`).pipe(
      map(({ weeklyHours }) => weeklyHours ?? []),
    );
  }

  save<Section extends LandingSection>(
    section: Section,
    settings: LandingUpdate[Section],
    file?: File,
    removeMedia = false,
  ) {
    const body = new FormData();
    body.set('settings', JSON.stringify(settings));
    if (file) body.set('file', file);
    if (removeMedia) body.set('removeMedia', 'true');

    return this.http.get<void>(`${API_BASE_URL}/auth/antiforgery`).pipe(
      switchMap(() => this.http.put<LandingSettingsData[Section]>(`${settingsUrl}/${section}`, body)),
    );
  }
}
