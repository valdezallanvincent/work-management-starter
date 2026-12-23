import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { SimilarItems } from './similar-items';

const SIMILAR_URL = '/api/v1/assistant/similar-work-items';

describe('SimilarItems', () => {
  let fixture: ComponentFixture<SimilarItems>;
  let backend: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(SimilarItems);
    fixture.componentRef.setInput('projectId', 'p1');
    type('');
    backend.expectOne('/api/v1/assistant').flush({ enabled: true });
  });

  afterEach(() => {
    backend.verify();
    vi.useRealTimers();
  });

  function type(title: string): void {
    fixture.componentRef.setInput('title', title);
    fixture.detectChanges();
  }

  function text(): string {
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).textContent;
  }

  it('asks once after typing pauses and lists the matches', () => {
    type('Pilot sc');
    vi.advanceTimersByTime(200);
    type('Pilot scanners');
    vi.advanceTimersByTime(500);

    const request = backend.expectOne(SIMILAR_URL);
    expect(request.request.body).toEqual({ projectId: 'p1', title: 'Pilot scanners' });
    request.flush([{ id: 'w1', title: 'Pilot new scanners', status: 'InProgress', assigneeName: null }]);

    expect(text()).toContain('Pilot new scanners');
    expect(text()).toContain('In progress');
    expect(text()).toContain('Unassigned');
    const link = (fixture.nativeElement as HTMLElement).querySelector('a')!;
    expect(link.getAttribute('href')).toBe('/work-items/w1');
    expect(link.target).toBe('_blank');
  });

  it('does not ask about a title that says too little', () => {
    type('  Pil ');
    vi.advanceTimersByTime(500);

    backend.expectNone(SIMILAR_URL);
    expect(text().trim()).toBe('');
  });

  it('stays silent when the model is not available, and tries again with the next title', () => {
    type('Pilot scanners');
    vi.advanceTimersByTime(500);
    backend.expectOne(SIMILAR_URL).flush({ code: 'ai_unavailable' }, { status: 503, statusText: 'Service Unavailable' });
    expect(text().trim()).toBe('');

    type('Pilot scanners at Leeds');
    vi.advanceTimersByTime(500);
    backend.expectOne(SIMILAR_URL).flush([{ id: 'w1', title: 'Pilot new scanners', status: 'Open', assigneeName: 'Priya' }]);
    expect(text()).toContain('Pilot new scanners');
  });
});
