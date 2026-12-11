import assert from 'node:assert/strict';

export async function verifyShopOdds({ cdp, js, until, button, fixture, resize }) {
  const proof = id => `document.querySelector('[data-testid="${id}"]')`;
  const expected = proof('tft-shop-luck-expected'), firstHit = proof('tft-shop-luck-first-hit');
  const observed = proof('tft-shop-luck-offers'), panel = proof('tft-shop-luck');
  await resize(1200, 800);
  const url = fixture + '?plugin=ready&language=en&luck=equalTier';
  await cdp('Page.navigate', { url });
  await until(() => js(`location.href===${JSON.stringify(url)} && [...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Shop / Roll-Down (1)')`),'shop odds fixture');
  await button('Shop / Roll-Down (1)');
  await until(() => js(`!!${panel}?.querySelector('select')`), 'shop champion selector');
  await js(`(() => { const control=${panel}.querySelector('select'); control.value='DA_19_Ahri'; control.dispatchEvent(new Event('change',{bubbles:true})); })()`);
  const conditionalChance = new Intl.NumberFormat('en', { style: 'percent', maximumFractionDigits: 1 }).format(1 - (10/11)**8);
  await until(() => js(`${expected}?.textContent==='0.727 copies' && ${firstHit}?.textContent.includes(${JSON.stringify(conditionalChance)})`), 'conditional same-tier expected copies and first-hit');
  assert.equal(await js(`${observed}.textContent`), '3 copies');
  assert.match(await js(`${panel}.innerText`), /4 complete shops \(20 slots\) out of 8 confirmed rerolls/);
  await js(`${panel}.querySelector('input').focus();true`);
  await cdp('Input.insertText', { text: '10' });
  await until(() => js(`${expected}?.textContent==='2 copies' && ${firstHit}?.textContent.includes('87.8%')`), 'manual scenario expected copies and chance');
  assert.equal(await js(`${observed}.textContent`), '3 copies');
  await cdp('Input.insertText', { text: '1' });
  await until(() => js(`${expected}?.textContent==='—' && !${firstHit} && ${panel}.querySelector('input').getAttribute('aria-invalid')==='true'`), 'invalid scenario cannot show modeled odds');
  console.log('PASS: the real Review → Shop panel separately renders observed offers, model expected copies, and model odds for a first offer.');
}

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
