import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { NotificationInboxService } from './notification-inbox.service';

describe('NotificationInboxService', () => {
  const url = '/api/v1/notifications';
  const list = {
    items: [{ id: 'n1', message: 'Dana assigned you "Pilot scanners".', workItemId: 'w1', createdAtUtc: '2030-01-01T00:00:00Z', readAtUtc: null }],
    unreadCount: 1,
  };

  it('keeps what it has and says so when loading fails', () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const service = TestBed.inject(NotificationInboxService);
    const http = TestBed.inject(HttpTestingController);

    service.load();
    http.expectOne(url).flush(list);
    expect(service.inbox().items.length).toBe(1);
    expect(service.loadFailed()).toBe(false);

    service.load();
    http.expectOne(url).flush(null, { status: 502, statusText: 'Bad Gateway' });
    expect(service.inbox().items.length).toBe(1);
    expect(service.loadFailed()).toBe(true);

    service.load();
    http.expectOne(url).flush({ items: [], unreadCount: 0 });
    expect(service.loadFailed()).toBe(false);
  });
});
