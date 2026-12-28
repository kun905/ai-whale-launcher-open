// SPDX-License-Identifier: AGPL-3.0-only
// This resource is built into the launcher. No code or URLs come from the WebView.
(() => {
  'use strict'
  if (window.top !== window || location.protocol !== 'app:' ||
      location.host !== '-' || location.username || location.password) return false
  const marker = Symbol.for('aiwhale.offline-zh.v1')
  if (window[marker]) return window[marker].ready === true
  const state = { ready: false }
  Object.defineProperty(window, marker, { value: state })
  const deadline = Date.now() + 24000
  function bind() {
    const client = window.__STATSIG__?.firstInstance
    if (!client || typeof client.getLayer !== 'function') {
      if (Date.now() < deadline) setTimeout(attempt, 25)
      return
    }
    const original = client.getLayer
    const views = new WeakMap()
    client.getLayer = function (...args) {
      const layer = Reflect.apply(original, this, args)
      if (args[0] !== '72216192' || !layer || typeof layer !== 'object' ||
          typeof layer.get !== 'function') return layer
      if (!views.has(layer)) {
        const view = Object.create(layer)
        Object.defineProperty(view, 'get', {
          value: (...query) => {
            // Supply a local default only where the UI asks for its language
            // resources. An explicit response from the service still wins.
            if (query[0] !== 'enable_i18n' || query[1] !== false) return layer.get(...query)
            query[1] = true
            const value = layer.get(...query)
            state.ready = value === true
            return value
          }
        })
        views.set(layer, view)
      }
      return views.get(layer)
    }
  }
  function attempt() {
    try { bind() } catch { state.ready = false }
  }
  attempt()
  return false
})()
