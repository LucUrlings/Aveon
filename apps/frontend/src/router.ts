import { createRouter, createWebHistory, type LocationQuery } from 'vue-router'
import { applyPageMetadata, type PageMetadata } from './seo'

declare module 'vue-router' {
  interface RouteMeta {
    seo?: Omit<PageMetadata, 'path'>
  }
}

const legacySearchQueryKeys = new Set(['origins', 'destinations', 'dates'])

export const isLegacyRootSearch = (path: string, query: LocationQuery) =>
  path === '/' && Object.keys(query).some((key) => legacySearchQueryKeys.has(key))

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    {
      path: '/',
      name: 'home',
      component: () => import('./pages/HomePage.vue'),
      meta: {
        seo: {
          title: 'Aveon · Flexible and multi-destination flight discovery',
          description: 'Search flexible airports and dates, build an exact route, or optimize a bounded multi-destination journey with transparent results.',
        },
      },
    },
    {
      path: '/search',
      name: 'search',
      component: () => import('./components/FlightSearch.vue'),
      meta: {
        seo: {
          title: 'Search flexible flights · Aveon',
          description: 'Search flights across multiple nearby airports and flexible dates, compare outbound options, and discover compatible returns.',
        },
      },
    },
    {
      path: '/explore',
      name: 'explore',
      component: () => import('./pages/ExplorePage.vue'),
      meta: {
        seo: {
          title: 'Explore direct flight destinations · Aveon',
          description: 'Choose an airport and explore its current direct-flight network on an interactive globe before continuing to flight search.',
        },
      },
    },
    {
      path: '/about',
      name: 'about',
      component: () => import('./pages/AboutPage.vue'),
      meta: {
        seo: {
          title: 'About Aveon · A wider way to discover flights',
          description: 'The best flight may be the one you were not going to search for. Learn how Aveon turns flexible airports and dates into journeys you can genuinely compare.',
        },
      },
    },
    {
      path: '/multi-destination',
      redirect: (to) => {
        const { mode, ...query } = to.query
        const optimizedSearch = mode === 'optimize' || (mode === undefined && typeof to.query.searchId === 'string')
        return { path: optimizedSearch ? '/optimize-trip' : '/build-route', query, replace: true }
      },
    },
    {
      path: '/build-route',
      name: 'build-route',
      component: () => import('./pages/BuildRoutePage.vue'),
      meta: {
        seo: {
          title: 'Build a multi-destination flight route · Aveon',
          description: 'Build an exact sequence of dated flights with flexible airport choices for every leg of your multi-destination route.',
        },
      },
    },
    {
      path: '/optimize-trip',
      name: 'optimize-trip',
      component: () => import('./pages/OptimizeTripPage.vue'),
      meta: {
        seo: {
          title: 'Optimize a multi-destination trip · Aveon',
          description: 'Compare complete multi-destination journeys, destination orders, and stay rules within transparent search limits.',
        },
      },
    },
    {
      path: '/how-it-works',
      name: 'how-it-works',
      component: () => import('./pages/HowSearchWorksPage.vue'),
      meta: {
        seo: {
          title: 'How Aveon flight search works',
          description: 'See how Aveon searches multiple airports and dates progressively, groups fares, and builds compatible return options without overwhelming your browser.',
        },
      },
    },
    {
      path: '/:pathMatch(.*)*',
      redirect: '/',
    },
  ],
  scrollBehavior: (to, from, savedPosition) => {
    if (savedPosition) return savedPosition
    return to.path === from.path ? false : { top: 0 }
  },
})

router.beforeEach((to, from) => {
  // The header and footer link to the bare search page, which would clear the current trip.
  if (from.name === 'search' && to.fullPath === '/search') return false
  if (!isLegacyRootSearch(to.path, to.query)) return true
  return { path: '/search', query: to.query, replace: true }
})

router.afterEach((to, from, failure) => {
  if (!failure && to.name !== from.name && to.meta.seo) applyPageMetadata({ ...to.meta.seo, path: to.path })
})
