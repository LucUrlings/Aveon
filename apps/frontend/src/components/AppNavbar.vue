<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { useAuth } from '../features/auth/useAuth'

const auth = useAuth()
const authMode = ref<'login' | 'register'>('login')
const authEmail = ref('')
const authPassword = ref('')
const authError = ref<string | null>(null)
const authSubmitting = ref(false)
const accountMenu = ref<HTMLDetailsElement | null>(null)
const navigation = ref<HTMLElement | null>(null)
const menuButton = ref<HTMLButtonElement | null>(null)
const menuOpen = ref(false)
const compactLayout = window.matchMedia?.('(max-width: max(64rem, 1024px))')

const closeNavigation = () => {
  menuOpen.value = false
}

const closeAccount = () => {
  if (accountMenu.value) accountMenu.value.open = false
}

const closeMenus = () => {
  closeNavigation()
  closeAccount()
}

const toggleNavigation = () => {
  closeAccount()
  menuOpen.value = !menuOpen.value
}

const preserveNavigationFocus = (event: FocusEvent) => {
  // A layout change can hide the focused control before matchMedia fires.
  if (event.relatedTarget || !(event.target instanceof HTMLElement) || event.target.getClientRects().length) return
  if (event.target === menuButton.value) navigation.value?.querySelector('a')?.focus()
  else menuButton.value?.focus()
}

const dismissOutside = (event: Event) => {
  if (!(event.target instanceof Node)) return
  if (!navigation.value?.contains(event.target)) closeNavigation()
  if (accountMenu.value?.open && !accountMenu.value.contains(event.target)) closeAccount()
}

const dismissWithEscape = (event: KeyboardEvent) => {
  if (event.key !== 'Escape' || event.defaultPrevented) return
  if (menuOpen.value) {
    closeNavigation()
    menuButton.value?.focus()
  } else if (accountMenu.value?.open) {
    closeAccount()
    accountMenu.value.querySelector('summary')?.focus()
  }
}

onMounted(() => {
  void auth.refresh()
  // Keep the backdrop in place until the tap has finished targeting it.
  document.addEventListener('click', dismissOutside)
  document.addEventListener('focusin', dismissOutside)
  document.addEventListener('keydown', dismissWithEscape)
  window.addEventListener('popstate', closeMenus)
  compactLayout?.addEventListener('change', closeNavigation)
})

onBeforeUnmount(() => {
  document.removeEventListener('click', dismissOutside)
  document.removeEventListener('focusin', dismissOutside)
  document.removeEventListener('keydown', dismissWithEscape)
  window.removeEventListener('popstate', closeMenus)
  compactLayout?.removeEventListener('change', closeNavigation)
})

const submitAuth = async () => {
  authError.value = null
  authSubmitting.value = true
  try {
    const credentials = { email: authEmail.value.trim(), password: authPassword.value }
    if (authMode.value === 'register') await auth.signUp(credentials)
    else await auth.signIn(credentials)
    authPassword.value = ''
    closeAccount()
  } catch (error) {
    authError.value = error instanceof Error ? error.message : 'Authentication failed.'
  } finally {
    authSubmitting.value = false
  }
}

const signOut = async () => {
  authError.value = null
  authSubmitting.value = true
  try {
    await auth.signOut()
    closeAccount()
  } catch (error) {
    authError.value = error instanceof Error ? error.message : 'Logout failed.'
  } finally {
    authSubmitting.value = false
  }
}

</script>

<template>
  <header class="site-header">
    <nav class="navbar" aria-label="Main navigation">
      <RouterLink class="navbar-brand" to="/" aria-label="Aveon home">
        <span class="navbar-logo" aria-hidden="true">
          <svg viewBox="0 0 24 24"><path d="M4 15.5 20 5l-5.3 14-3.1-5.2L4 15.5Z" /></svg>
        </span>
        <span class="navbar-wordmark">Aveon</span>
        <span class="navbar-product">Flight discovery</span>
      </RouterLink>

      <div ref="navigation" class="navbar-navigation" @focusout="preserveNavigationFocus">
        <button
          ref="menuButton"
          class="navbar-toggle"
          type="button"
          aria-controls="navbar-links"
          :aria-label="menuOpen ? 'Close navigation' : 'Open navigation'"
          :aria-expanded="menuOpen"
          @click="toggleNavigation"
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path :d="menuOpen ? 'M6 6l12 12M18 6 6 18' : 'M3 6h18M3 12h18M3 18h18'" />
          </svg>
        </button>
        <div id="navbar-links" class="navbar-links" @click="closeNavigation">
          <RouterLink to="/" exact-active-class="active">
            <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3 10 12 3l9 7v10H15v-7H9v7H3Z" /></svg>
            Home
          </RouterLink>
          <RouterLink to="/search" active-class="active">
            <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="10.5" cy="10.5" r="7" /><path d="m16 16 5 5" /></svg>
            Search
          </RouterLink>
          <RouterLink to="/explore" active-class="active">
            <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9.5" /><path d="m16 8-2.5 5.5L8 16l2.5-5.5Z" /></svg>
            Explore
          </RouterLink>
          <RouterLink to="/build-route" active-class="active">
            <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="5" cy="5" r="2.5" /><circle cx="19" cy="19" r="2.5" /><path d="M7.5 5H17a3.5 3.5 0 0 1 0 7H7a3.5 3.5 0 0 0 0 7h9.5" /></svg>
            Build route
          </RouterLink>
          <RouterLink to="/optimize-trip" active-class="active">
            <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m10 5 2.3 6.7L19 14l-6.7 2.3L10 23l-2.3-6.7L1 14l6.7-2.3ZM19 2v6m-3-3h6" /></svg>
            Optimize trip
          </RouterLink>
          <RouterLink to="/how-it-works" active-class="active">
            <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9.5" /><path d="M9 9a3 3 0 1 1 4.5 2.6C12.5 12.2 12 13 12 14m0 3v.1" /></svg>
            How it works
          </RouterLink>
          <RouterLink to="/about" active-class="active">
            <svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="9.5" /><path d="M12 7v.1m0 4V17" /></svg>
            About
          </RouterLink>
          <a href="https://github.com/LucUrlings/Aveon" target="_blank" rel="noreferrer">
            <svg viewBox="0 0 24 24" aria-hidden="true"><path d="m7 7-5 5 5 5M17 7l5 5-5 5M14 4l-4 16" /></svg>
            Source <span aria-hidden="true">↗</span>
          </a>
        </div>
      </div>

      <div class="navbar-account">
        <details ref="accountMenu" class="account-menu">
          <summary @click="closeNavigation">
            <span class="account-avatar" aria-hidden="true">
              <svg viewBox="0 0 24 24">
                <path v-if="auth.isAuthenticated.value" d="m5 12 5 5L19 7" />
                <template v-else>
                  <circle cx="12" cy="8" r="3.5" />
                  <path d="M5 20a7 6 0 0 1 14 0" />
                </template>
              </svg>
            </span>
            <span>{{ auth.isAuthenticated.value ? 'Account' : 'Sign in' }}</span>
          </summary>

          <div class="account-popover">
            <template v-if="auth.isAuthenticated.value">
              <p class="account-kicker">Signed in as</p>
              <strong>{{ auth.user.value.email }}</strong>
              <button class="account-secondary-button" type="button" :disabled="authSubmitting" @click="signOut">
                {{ authSubmitting ? 'Signing out…' : 'Sign out' }}
              </button>
            </template>

            <form v-else :aria-busy="authSubmitting" @submit.prevent="submitAuth">
              <div>
                <p class="account-kicker">Your Aveon account</p>
                <strong>{{ authMode === 'login' ? 'Welcome back' : 'Create an account' }}</strong>
              </div>
              <label><span>Email</span><input v-model="authEmail" type="email" autocomplete="email" required /></label>
              <label>
                <span>Password</span>
                <input v-model="authPassword" type="password" :autocomplete="authMode === 'register' ? 'new-password' : 'current-password'" required />
              </label>
              <p v-if="authError" class="account-error" role="alert">{{ authError }}</p>
              <button class="account-primary-button" type="submit" :disabled="authSubmitting">
                {{ authSubmitting ? 'Working…' : authMode === 'login' ? 'Sign in' : 'Register' }}
              </button>
              <button class="account-mode-button" type="button" @click="authMode = authMode === 'login' ? 'register' : 'login'">
                {{ authMode === 'login' ? 'New here? Create an account' : 'Already registered? Sign in' }}
              </button>
            </form>
          </div>
        </details>
      </div>
    </nav>
  </header>
</template>

<style scoped src="./AppNavbar.css"></style>
