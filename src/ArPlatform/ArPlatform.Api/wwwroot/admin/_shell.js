async function apiJson(url, opts) {
  const res = await fetch(url, opts);
  const txt = await res.text();
  let data = null;
  try { data = txt ? JSON.parse(txt) : null; } catch { /* ignore */ }
  if (!res.ok) {
    const msg = (data && (data.detail || data.title)) ? (data.detail || data.title) : txt;
    const err = new Error(msg || ('HTTP ' + res.status));
    err.status = res.status;
    throw err;
  }
  return data;
}

async function ensureAdmin() {
  try {
    await apiJson('/api/admin/merchants');
    return true;
  } catch (e) {
    if (e.status === 401) {
      window.location.href = '/admin/login.html';
      return false;
    }
    throw e;
  }
}

async function adminLogout() {
  await fetch('/api/admin/logout', { method: 'POST' });
  window.location.href = '/admin/login.html';
}
