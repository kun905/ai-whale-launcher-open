// SPDX-License-Identifier: AGPL-3.0-only
// Run with node tests/OfflineChinese.cjs. No desktop, account, network or real timers.
'use strict'
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const test = require('node:test')
const vm = require('node:vm')

const script = new vm.Script(fs.readFileSync(path.join(__dirname, '../resources/offline-zh.js'), 'utf8'),
  { filename: 'offline-zh.js' })
const marker = Symbol.for('aiwhale.offline-zh.v1')
const language = '72216192'

function sandbox({ location = {}, framed = false } = {}) {
  let now = 0
  const queue = []
  const window = {}
  window.top = framed ? {} : window
  window.location = { protocol: 'app:', host: '-', username: '', password: '', ...location }
  const context = vm.createContext({
    window, location: window.location,
    Date: { now: () => now },
    setTimeout(fn, ms) {
      assert.ok(typeof fn === 'function' && Number.isFinite(ms) && ms > 0)
      queue.push({ fn, ms })
    }
  }, { codeGeneration: { strings: false, wasm: false } })
  function step() {
    const timer = queue.shift()
    assert.ok(timer, 'expected a pending retry')
    now += timer.ms
    timer.fn()
  }
  return {
    window, queue, step, run: () => script.runInContext(context, { timeout: 1000 }),
    elapsed: () => now,
    ready: () => window[marker]?.ready === true
  }
}

function sdk(value) {
  const calls = []
  const unrelated = Object.freeze({ get: (_key, fallback) => fallback })
  const identity = Object.freeze({ locale: 'zh-CN' })
  const layer = Object.freeze({
    identity,
    get(key, fallback, ...tail) {
      assert.equal(this, layer, 'the real layer remains the receiver')
      calls.push([key, fallback, ...tail])
      return key === 'enable_i18n' && value !== undefined ? value : fallback
    }
  })
  const client = {
    identity,
    getLayer(name, options) {
      assert.equal(this, client, 'the real client remains the receiver')
      calls.push([name, options])
      return name === language ? layer : unrelated
    }
  }
  return { instance: { firstInstance: client }, layer, client, unrelated, calls, identity }
}

test('only the local top-level desktop document may bind', () => {
  for (const config of [
    { framed: true }, ...[
      { protocol: 'https:' }, { protocol: 'file:' }, { host: 'other' },
      { host: '-:123' }, { host: '-.example' }, { username: 'x' }, { password: 'x' }
    ].map(location => ({ location }))
  ]) {
    const page = sandbox(config)
    const mock = sdk()
    const previous = mock.client.getLayer
    page.window.__STATSIG__ = mock.instance
    assert.equal(page.run(), false)
    assert.equal(mock.client.getLayer, previous)
    assert.equal(page.window[marker], undefined)
    assert.equal(page.queue.length, 0)
  }
})

test('only the missing false language default changes and repeated loads are idempotent', () => {
  const page = sandbox()
  const mock = sdk()
  page.window.__STATSIG__ = mock.instance
  assert.equal(page.run(), false)
  const getLayer = mock.client.getLayer
  const options = Object.freeze({ extra: 42 })
  const view = mock.client.getLayer(language, options)
  assert.equal(mock.calls[0][1], options)
  assert.equal(view.identity, mock.identity)
  assert.equal(mock.client.identity, mock.identity)
  assert.equal(mock.instance.firstInstance, mock.client)
  assert.equal(mock.client.getLayer('other'), mock.unrelated)
  assert.equal(mock.unrelated.get('enable_i18n', false), false)
  assert.equal(view.get('locale_source', 'SYSTEM'), 'SYSTEM')
  assert.equal(view.get('different_setting', false), false)
  assert.equal(view.get('enable_i18n', null), null)
  assert.equal(view.get('enable_i18n', true), true)
  assert.equal(page.ready(), false)
  assert.equal(view.get('enable_i18n', false, options), true)
  assert.deepEqual(mock.calls.at(-1), ['enable_i18n', true, options])
  assert.equal(page.ready(), true)
  assert.equal(mock.layer.get('enable_i18n', false), false, 'no change to the original layer')
  assert.equal(page.run(), true)
  assert.equal(mock.client.getLayer, getLayer)
  assert.equal(mock.client.getLayer(language), view)
  assert.equal(page.ready(), true)
  assert.equal(page.queue.length, 0)
})

test('explicit false and true from the service are respected', () => {
  for (const value of [false, true]) {
    const page = sandbox()
    const mock = sdk(value)
    page.window.__STATSIG__ = mock.instance
    page.run()
    assert.equal(mock.client.getLayer(language).get('enable_i18n', false), value)
    assert.equal(page.ready(), value)
    assert.equal(page.run(), value)
  }
})

test('one timer chain handles a late SDK without creating duplicate wrappers', () => {
  const page = sandbox()
  page.run()
  page.run()
  assert.equal(page.queue.length, 1)
  page.step()
  const mock = sdk()
  page.window.__STATSIG__ = mock.instance
  page.step()
  assert.equal(page.queue.length, 0)
  assert.equal(mock.client.getLayer(language).get('enable_i18n', false), true)
  assert.equal(page.ready(), true)
})

test('a slow desktop can initialize translations after the former 16 second cutoff', () => {
  const page = sandbox()
  page.run()
  while (page.elapsed() < 17000) page.step()
  const mock = sdk()
  page.window.__STATSIG__ = mock.instance
  page.step()
  assert.equal(mock.client.getLayer(language).get('enable_i18n', false), true)
  assert.equal(page.ready(), true)
  assert.equal(page.queue.length, 0)
})

test('without an SDK retries end at the deadline and leave no work pending', () => {
  const page = sandbox()
  page.run()
  let count = 0
  while (page.queue.length) {
    assert.ok(++count <= 1000, 'unbounded retry loop')
    page.step()
  }
  assert.ok(page.elapsed() >= 24000 && page.elapsed() <= 24250)
  assert.equal(page.ready(), false)
  const mock = sdk()
  page.window.__STATSIG__ = mock.instance
  assert.equal(mock.client.getLayer(language).get('enable_i18n', false), false)
})

for (const delayed of [false, true]) {
  test('a read-only SDK is left intact ' + (delayed ? 'after a retry' : 'on first load'), () => {
    const page = sandbox()
    if (delayed) page.run()
    const mock = sdk()
    const previous = mock.client.getLayer
    Object.freeze(mock.client)
    page.window.__STATSIG__ = mock.instance
    assert.doesNotThrow(delayed ? page.step : page.run)
    assert.equal(mock.client.getLayer, previous)
    assert.equal(page.ready(), false)
    assert.equal(page.queue.length, 0)
  })
}
