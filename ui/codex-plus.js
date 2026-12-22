// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 BigPizzaV3 and CodexPlusPlus contributors.
// Copied from apps/codex-plus-manager/src/native-auth-model.ts at
// 52538d963f30740ac0fb37fa6a0eccdf5168d210. Modified by AI Whale on
// 2026-12-19: stripped types, kept the official account path only and
// adapted to the launcher's existing bridge. See NOTICE.md.
const officialAccounts = (() => {
"use strict";

function nativeAuthSelection(state) {
  if (state.selection?.mode === "account") return `account:${state.selection.accountRef}`;
  return "";
}

function savedAuthLabel(account) {
  const label = account.name || account.email || account.id;
  const email = account.email && account.email !== label ? ` · ${account.email}` : "";
  const workspace = account.workspaceId ? ` · ${account.workspaceId}` : "";
  return `${label}${email}${workspace}`;
}

function loginIdentityArgs(value) {
  if (value.startsWith("account:")) return { kind: "account", accountRef: value.slice("account:".length) };
  return { kind: "none", accountRef: null };
}

return Object.freeze({nativeAuthSelection, savedAuthLabel, loginIdentityArgs});
})();

// apps/codex-plus-manager/src/side-indicator.ts, CodexPlusPlus 65938ce359fd35f09d85bab198020d4157adbc2c.
// AI Whale 2026-12-22. Replace React hooks with a DOM event adapter.
/** 滑动时长，与子页面列表展开 / 收起的过渡（cursor-ui.css 的 .cx-side-subnav-wrap）一致。 */
const SIDE_INDICATOR_MS = 220;

/** 缓出：起步快、收尾慢，观感接近 --motion-ease。 */
function easeOut(progress) {
  const clamped = Math.min(1, Math.max(0, progress));
  return 1 - (1 - clamped) ** 3;
}

/** 色块在 progress（0–1）时的位置：从起点滑向终点。终点每帧重新量，所以列表展开途中也跟得上。 */
function indicatorFrame(from, to, progress) {
  const eased = easeOut(progress);
  const mix = (start, end) => start + (end - start) * eased;
  return { x: mix(from.x, to.x), y: mix(from.y, to.y), width: mix(from.width, to.width), height: mix(from.height, to.height) };
}

/** 当前该铺底色的条目：选中的入口或子页面；展开了子页面的 Agent 行只加粗不铺底，收起的列表里的不算。 */
function findTarget(nav) {
  const candidates = nav.querySelectorAll(".cx-side-item.active:not(.has-subnav), .cx-side-subitem.active");
  for (const element of candidates) {
    if (!element.closest('.cx-side-subnav-wrap[data-open="false"]')) return element;
  }
  return null;
}

/** 条目相对导航滚动内容的位置（色块是导航里的绝对定位元素，跟着内容一起滚）。 */
function measure(nav, element) {
  const base = nav.getBoundingClientRect();
  const rect = element.getBoundingClientRect();
  return {
    x: rect.left - base.left - nav.clientLeft + nav.scrollLeft,
    y: rect.top - base.top - nav.clientTop + nav.scrollTop,
    width: rect.width,
    height: rect.height,
  };
}

/**
 * 让 nav 里的 `.cx-side-indicator` 跟着选中项走。
 * signature 变了（换页、换 Agent、收起 / 展开）就滑过去；其余重渲染和尺寸变化只对齐、不做动画。
 * 导航上的 `data-indicator` 表示色块已接管，样式据此把条目自己的选中底色去掉；脚本没跑起来时条目照旧自己铺底。
 */

function createSideIndicator(nav) {
  const state = {nav: null, signature: null, rect: null, frame: 0}
  function update(signature) {
    const pill = nav?.querySelector(":scope > .cx-side-indicator");
    if (!nav || !pill) return;

    const place = (progress, from) => {
      const target = findTarget(nav);
      if (!target) {
        // 切 Agent 时「当前 Agent」先变、页面稍后才变，中间一小段没有选中项：先原地不动，
        // 新选中项出现后从这里滑过去；这一段过完还是没有才淡出。
        if (progress >= 1) pill.style.opacity = "0";
        return;
      }
      const to = measure(nav, target);
      const rect = from ? indicatorFrame(from, to, progress) : to;
      pill.style.transform = `translate3d(${rect.x}px, ${rect.y}px, 0)`;
      pill.style.width = `${rect.width}px`;
      pill.style.height = `${rect.height}px`;
      pill.style.borderRadius = getComputedStyle(target).borderRadius;
      pill.style.opacity = "1";
      state.rect = rect;
    };

    const sameNav = state.nav === nav;
    const changed = !sameNav || state.signature !== signature;
    state.nav = nav;
    state.signature = signature;
    nav.setAttribute("data-indicator", "");
    if (!changed) {
      // 普通重渲染：没有在滑就对齐一下（条目增减、文字变化）。
      if (!state.frame) place(1, null);
      return;
    }

    window.cancelAnimationFrame(state.frame);
    state.frame = 0;
    // 换了一个导航（主导航 ↔ 设置目录）或还没有过选中项：直接出现在目标上，不从旧位置滑过来。
    const from = sameNav ? state.rect : null;
    const reduced = typeof window.matchMedia === "function" && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    if (reduced) {
      place(1, null);
      return;
    }
    const started = performance.now();
    // 整段时长都逐帧重量终点：子页面列表这时也在展开 / 收起，条目的位置一直在变。
    const step = (now) => {
      const progress = Math.min(1, (now - started) / SIDE_INDICATOR_MS);
      place(progress, from);
      state.frame = progress < 1 ? window.requestAnimationFrame(step) : 0;
    };
    place(0, from);
    state.frame = window.requestAnimationFrame(step);

  }
  if (typeof ResizeObserver !== 'undefined') {
    const observer = new ResizeObserver(() => update(state.signature));
    observer.observe(nav);
    for (const group of nav.querySelectorAll(":scope > .cx-side-group")) observer.observe(group);
  }
  return update;
}
