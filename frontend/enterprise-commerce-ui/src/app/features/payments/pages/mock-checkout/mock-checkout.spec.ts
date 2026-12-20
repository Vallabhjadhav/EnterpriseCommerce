import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MockCheckout } from './mock-checkout';

describe('MockCheckout', () => {
  let component: MockCheckout;
  let fixture: ComponentFixture<MockCheckout>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [MockCheckout],
    }).compileComponents();

    fixture = TestBed.createComponent(MockCheckout);
    component = fixture.componentInstance;
    await fixture.whenStable();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
