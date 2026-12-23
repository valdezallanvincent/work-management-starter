import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { WorkItemDetails } from '../../shared/models/work-item.models';
import { WorkItemFormData, WorkItemFormDialog } from './work-item-form-dialog';

describe('WorkItemFormDialog', () => {
  async function open(data: WorkItemFormData, aiEnabled: boolean): Promise<ComponentFixture<WorkItemFormDialog>> {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: MatDialogRef, useValue: {} },
        { provide: MAT_DIALOG_DATA, useValue: data },
      ],
    });
    const fixture = TestBed.createComponent(WorkItemFormDialog);
    TestBed.inject(HttpTestingController).expectOne('/api/v1/assistant').flush({ enabled: aiEnabled });
    await fixture.whenStable();
    return fixture;
  }

  const similarItems = (fixture: ComponentFixture<WorkItemFormDialog>) =>
    (fixture.nativeElement as HTMLElement).querySelector('app-similar-items');

  it('looks for similar items while a new one is written', async () => {
    expect(similarItems(await open({ projectId: 'p1' }, true))).not.toBeNull();
  });

  it('hides that when AI is off', async () => {
    expect(similarItems(await open({ projectId: 'p1' }, false))).toBeNull();
  });

  it('hides that when an existing item is edited, which would only find itself', async () => {
    const existing = { projectId: 'p1', title: 'Pilot new scanners', priority: 'Low' } as WorkItemDetails;
    expect(similarItems(await open({ existing }, true))).toBeNull();
  });
});
