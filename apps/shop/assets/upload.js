// The product page's picture upload: each file goes straight to the bucket
// with an address the shop signs, then the shop records it.
document.getElementById('upload').onclick = async () => {
  const product = document.getElementById('upload').dataset.product;
  const files = document.getElementById('file').files, status = document.getElementById('uploadStatus');
  const form = fields => ({ method: 'POST', headers: { 'content-type': 'application/x-www-form-urlencoded' }, body: new URLSearchParams(fields) });
  for (const f of files) {
    status.textContent = 'Uploading ' + f.name + '…';
    const signed = await fetch('/admin/products/' + product + '/images/sign', form({ name: f.name })).then(r => r.json());
    if (!signed.url) { status.textContent = signed.error || 'Could not upload'; return; }
    const put = await fetch(signed.url, { method: 'PUT', headers: { 'content-type': f.type || 'application/octet-stream' }, body: f });
    if (!put.ok) { status.textContent = 'The bucket refused the upload (' + put.status + '): check its CORS rule on the Setup page.'; return; }
    await fetch('/admin/products/' + product + '/images', form({ key: signed.key, alt: f.name.replace(/\.[^.]+$/, '') }));
  }
  location.reload();
};
