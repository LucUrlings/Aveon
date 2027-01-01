import { computed, ref } from 'vue'
import { getSearchSession, searchFlightsRequest } from './api'
import type { SearchRequest, SearchResultsQuery, SearchSessionResponse } from './types'

const REQUEST_TIMEOUT_MS = 15_000
const POLL_INTERVAL_MS = 1000
const RETRY_DELAYS_MS = [1000, 2000]
type ReadMode = 'resume' | 'poll' | 'refresh' | 'append'

// A session read can safely be retried. A POST could already have started paid provider work.
const requestWithTimeout = async <T>(controller: AbortController, request: (signal: AbortSignal) => Promise<T>) => {
  const { signal } = controller
  const timer = window.setTimeout(
    () => controller.abort(new Error('The search request timed out.')),
    REQUEST_TIMEOUT_MS,
  )
  try {
    return await Promise.race([
      request(signal),
      new Promise<never>((_, reject) => {
        signal.addEventListener('abort', () => reject(signal.reason), { once: true })
      }),
    ])
  } finally {
    window.clearTimeout(timer)
  }
}

type SearchSessionOptions = {
  buildQuery: () => SearchResultsQuery
  buildRequest: () => SearchRequest
  getSearchKey: () => string | null
  validateRequest: () => string | null
  onSearchReset: () => void
  onSearchAccepted: () => void
}

export const useSearchSession = (options: SearchSessionOptions) => {
  const loading = ref(false)
  const formError = ref<string | null>(null)
  const error = ref<string | null>(null)
  const searchSession = ref<SearchSessionResponse | null>(null)
  const response = computed(() => searchSession.value?.response ?? null)
  const loadedResults = computed(() => response.value?.results ?? [])
  const currentPage = ref(1)
  const lastExecutedSearchKey = ref<string | null>(null)
  const pendingRead = ref<ReadMode | null>(null)
  const failedRead = ref<ReadMode | null>(null)
  const isExpired = ref(false)
  const isLoadingMore = computed(() => pendingRead.value === 'append')
  const isRefreshing = computed(() => pendingRead.value === 'refresh')
  const refreshFailed = computed(() => {
    if (failedRead.value === 'refresh') return true
    if (isRefreshing.value || loadedResults.value.length > 0) return false
    return failedRead.value === 'poll' || searchSession.value?.status === 'failed'
  })
  const canRetry = computed(() => failedRead.value !== null && !isExpired.value)
  const isPolling = computed(() => searchSession.value?.status === 'running' && !failedRead.value)
  const hasMoreResults = computed(() =>
    !failedRead.value && !isPolling.value && !isRefreshing.value &&
    currentPage.value < (response.value?.pagination.totalPages ?? 0))

  let activeRequest: AbortController | null = null
  let timer: number | undefined
  let queryKey = ''
  let searchId: string | null = null

  const setSession = (session: SearchSessionResponse, append = false) => {
    const page = { ...session.response }
    if (append) {
      const byId = new Map(loadedResults.value.map(result => [result.id, result]))
      for (const result of page.results) byId.set(result.id, result)
      page.results = [...byId.values()]
    }
    searchSession.value = { ...session, response: page }
  }

  const cancelPending = () => {
    window.clearTimeout(timer)
    activeRequest?.abort()
    activeRequest = null
    pendingRead.value = null
  }

  const loadSession = async (mode: ReadMode, attempt = 0): Promise<void> => {
    const id = searchId
    if (!id || isExpired.value) return

    const page = mode === 'append' ? currentPage.value + 1 : 1
    const query = options.buildQuery()
    queryKey = JSON.stringify(query)
    if (mode === 'resume') loading.value = true
    pendingRead.value = mode
    failedRead.value = null
    const controller = new AbortController()
    activeRequest = controller

    try {
      const session = await requestWithTimeout(controller, signal =>
        getSearchSession(id, { ...query, page }, signal))
      if (controller !== activeRequest) return
      // Route filters can change before the first response enables normal refreshes.
      if (mode === 'resume' && JSON.stringify(options.buildQuery()) !== queryKey) return loadSession('resume')

      setSession(session, mode === 'append')
      error.value = session.errorMessage ?? null
      currentPage.value = page
      pendingRead.value = null
      if (mode === 'resume') {
        loading.value = false
        options.onSearchAccepted()
      }
      if (session.status === 'running') {
        timer = window.setTimeout(() => void loadSession('poll'), POLL_INTERVAL_MS)
      }
    } catch (cause) {
      if (controller !== activeRequest) return

      const { status, retryAfterMs = 0 } = (cause ?? {}) as { status?: number; retryAfterMs?: number }
      const transient = !status || status === 408 || status === 429 || status >= 500
      const delay = RETRY_DELAYS_MS[attempt]
      if (mode !== 'append' && transient && delay !== undefined && retryAfterMs <= REQUEST_TIMEOUT_MS) {
        timer = window.setTimeout(() => void loadSession(mode, attempt + 1), Math.max(delay, retryAfterMs))
        return
      }

      pendingRead.value = null
      loading.value = false
      failedRead.value = mode
      isExpired.value = status === 404 || status === 410
      error.value = isExpired.value
        ? 'This search has expired. Start a new search to see current fares.'
        : cause instanceof Error ? cause.message : 'Unable to load flight results.'
    } finally {
      if (controller === activeRequest) activeRequest = null
    }
  }

  const scheduleRefresh = () => {
    if (!searchSession.value?.searchId || isExpired.value) return
    const nextKey = JSON.stringify(options.buildQuery())
    if (nextKey === queryKey) return
    queryKey = nextKey

    // Invalidate the previous query immediately, including any page being appended.
    cancelPending()
    pendingRead.value = 'refresh'
    failedRead.value = null
    error.value = null
    currentPage.value = 1
    if (response.value) response.value.results = []
    timer = window.setTimeout(() => void loadSession('refresh'), 200)
  }

  const resetSession = () => {
    cancelPending()
    searchId = null
    lastExecutedSearchKey.value = null
    loading.value = false
    formError.value = null
    error.value = null
    isExpired.value = false
    failedRead.value = null
    searchSession.value = null
    currentPage.value = 1
    options.onSearchReset()
  }

  const search = async (resumeId?: string) => {
    formError.value = options.validateRequest()
    if (formError.value) return

    resetSession()
    loading.value = true
    // Keep the URL as a draft until we have a session that a reload can resume.
    const submittedKey = options.getSearchKey()
    if (resumeId) {
      searchId = resumeId
      lastExecutedSearchKey.value = submittedKey
      return loadSession('resume')
    }

    const controller = new AbortController()
    activeRequest = controller
    try {
      const session = await requestWithTimeout(controller, signal =>
        searchFlightsRequest(options.buildRequest(), signal))
      if (controller !== activeRequest) return

      searchId = session.searchId
      lastExecutedSearchKey.value = submittedKey
      setSession(session)
      loading.value = false
      options.onSearchAccepted()
      await loadSession('poll')
    } catch (cause) {
      if (controller !== activeRequest) return
      loading.value = false
      error.value = cause instanceof Error ? cause.message : 'Unable to start a search.'
    } finally {
      if (controller === activeRequest) activeRequest = null
    }
  }

  const loadNextPage = async () => {
    if (pendingRead.value || !hasMoreResults.value) return
    await loadSession('append')
  }

  const retry = async () => {
    if (!failedRead.value || isExpired.value) return
    error.value = null
    await loadSession(failedRead.value)
  }

  return {
    loading,
    formError,
    error,
    response,
    searchSession,
    loadedResults,
    currentPage,
    isLoadingMore,
    isRefreshing,
    refreshFailed,
    isExpired,
    canRetry,
    canRetryPage: computed(() => canRetry.value && failedRead.value === 'append'),
    retry,
    isPolling,
    hasMoreResults,
    lastExecutedSearchKey,
    resetSession,
    search,
    scheduleRefresh,
    loadNextPage,
    dispose: cancelPending,
  }
}
