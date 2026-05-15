async function merchantPing() {
  // lightweight check: merchant-only upload endpoint should 401/403 if not logged in.
  // We'll call it with an empty request body that will produce 400 if authenticated.
  const res = await fetch('/api/upload/image', { method: 'POST' });
  if (res.status === 401) {
    window.location.href = '/m/login.html';
    return false;
  }
  if (res.status === 403) {
    // inactive
    window.location.href = '/m/login.html';
    return false;
  }
  return true;
}

async function merchantLogout() {
  await fetch('/api/merchant/logout', { method: 'POST' });
  window.location.href = '/m/login.html';
}
