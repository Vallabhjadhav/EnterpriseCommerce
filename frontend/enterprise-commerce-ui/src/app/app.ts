import { Component, inject, signal } from '@angular/core';
import { ReactiveFormsModule, FormBuilder, Validators } from '@angular/forms';
import { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';
import { RouterLink, RouterOutlet } from '@angular/router';
import { AuthService } from './core/services/auth';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, ReactiveFormsModule],
  templateUrl: './app.html',
  styleUrl: './app.scss'
})
export class App {
  protected readonly auth = inject(AuthService);
  private readonly fb = inject(FormBuilder);
  protected readonly title = signal('EnterpriseCommerce');
  protected readonly loginError = signal('');
  protected readonly authMessage = signal('');
  protected readonly authMode = signal<'login' | 'register'>('login');
  protected readonly loginForm = this.fb.nonNullable.group({
    email: ['customer@enterprisecommerce.local', Validators.required],
    password: ['Customer123!', Validators.required]
  });
  protected readonly registerForm = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', [Validators.required, Validators.minLength(8)]],
    confirmPassword: ['', [Validators.required]]
  }, { validators: this.passwordsMatchValidator() });

  protected passwordsMatchValidator(): ValidatorFn {
    return (control: AbstractControl): ValidationErrors | null => {
      const password = control.get('password')?.value;
      const confirmPassword = control.get('confirmPassword')?.value;
      return password && confirmPassword && password !== confirmPassword
        ? { passwordMismatch: true }
        : null;
    };
  }

  protected setAuthMode(mode: 'login' | 'register'): void {
    this.authMode.set(mode);
    this.loginError.set('');
    this.authMessage.set('');
  }

  protected login(): void {
    if (this.loginForm.invalid) return;
    const value = this.loginForm.getRawValue();
    this.loginError.set('');
    this.auth.login(value.email, value.password).subscribe({
      next: () => this.auth.closeAuthPanel(),
      error: () => this.loginError.set('Login failed')
    });
  }

  protected logout(): void {
    this.auth.logout();
  }

  protected register(): void {
    if (this.registerForm.invalid) {
      this.registerForm.markAllAsTouched();
      return;
    }
    const value = this.registerForm.getRawValue();
    this.loginError.set('');
    this.authMessage.set('');
    this.auth.register(value.email, value.password, value.confirmPassword).subscribe({
      next: user => {
        this.authMessage.set(`Account created for ${user.email}. You can now sign in.`);
        this.loginForm.patchValue({ email: user.email, password: '' });
        this.registerForm.reset();
        this.setAuthMode('login');
      },
      error: error => {
        this.loginError.set(error.error?.detail ?? 'Unable to create account.');
      }
    });
  }
}
