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
