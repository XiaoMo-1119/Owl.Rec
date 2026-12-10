import assert from 'node:assert/strict';

export async function verifyShopRescan({ cdp, js, until, button, fixture, resize }) {
  const proof = id => `document.querySelector('[data-testid="${id}"]')`;
  await resize(1200,800);
  const url = fixture + '?plugin=ready&language=en&luck=shopProofOld&purchaseRescan';
  await cdp('Page.navigate',{url});
  await until(() => js(`location.href===${JSON.stringify(url)} && [...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Shop / Roll-Down (1)')`),'old saved shop review');
  await button('Shop / Roll-Down (1)');
  await until(() => js(`!!document.querySelector('[data-champion-id="DA_19_Ahri"]')`),'playable roster');
  await js(`document.querySelector('[data-champion-id="DA_19_Ahri"]').click();true`);
  const acquired = proof('tft-shop-luck-acquired'), upper = proof('tft-shop-evidence-summary');
  await until(() => js(`${acquired}?.textContent==='—' && !!${proof('tft-shop-luck-two-star-unverified')}`),'unverified starting metrics');
  const prior = await js(`${upper}.innerText`);
  await button('Re-analyze');
  await js(`const options=[...document.querySelectorAll('label input[type=checkbox]')];options[0].click();options[2].click();true`);
  await button('Start analysis');
  await until(() => js(`!!document.documentElement.dataset.purchaseRescan`),'actual shop reanalysis command');
  const scope = await js(`JSON.parse(document.documentElement.dataset.purchaseRescan)`);
  assert.deepEqual([scope.includeAugments,scope.includeShop,scope.includeTraits],[false,true,false]);
  await js(`window.dispatchEvent(new Event('fixture:shopRescan'));window.dispatchEvent(new Event('fixture:shopRescanDone')); true`);
  await until(() => js(`/^1\\b/.test(${acquired}?.textContent) && !!${proof('tft-shop-luck-two-star')} && ${upper}.innerText!==${JSON.stringify(prior)}`),'updated timestamp, buys and top summary without reopening');
  assert.equal(await js(`${proof('tft-shop-luck-offers')}.textContent`),'—');
  console.log('PASS: actual shop-only rescan refreshes the open upper summary, selected two-star window and purchase count without inventing offers.');
}
