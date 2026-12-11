import assert from 'node:assert/strict';

export async function verifyShopOdds({ cdp, js, until, button, fixture, resize }) {
  const proof = id => `document.querySelector('[data-testid="${id}"]')`;
  const expected = proof('tft-shop-luck-expected'), firstHit = proof('tft-shop-luck-first-hit');
  const observed = proof('tft-shop-luck-offers'), panel = proof('tft-shop-luck');
  await resize(1200, 800);
  const url = fixture + '?plugin=ready&language=en&luck=equalTier&chronology';
  await cdp('Page.navigate', { url });
  await until(() => js(`location.href===${JSON.stringify(url)} && [...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Shop / Roll-Down (1)')`),'shop odds fixture');
  await button('Shop / Roll-Down (1)');
  await until(() => js(`!!${panel}?.querySelector('select')`), 'shop champion selector');
  await js(`(() => { const control=${panel}.querySelector('select'); control.value='DA_19_Ahri'; control.dispatchEvent(new Event('change',{bubbles:true})); })()`);
  const conditionalChance = new Intl.NumberFormat('en', { style: 'percent', maximumFractionDigits: 1 }).format(1 - (10/11)**8);
  await until(() => js(`${expected}?.textContent==='0.727 copies' && ${firstHit}?.textContent.includes(${JSON.stringify(conditionalChance)})`), 'conditional same-tier expected copies and first-hit');
  assert.equal(await js(`${observed}.textContent`), '3 copies');
  assert.match(await js(`${panel}.innerText`), /4 complete shops \(20 slots\) out of 8 confirmed rerolls/);
  const earlier = proof('tft-shop-earlier-probability');
  await until(() => js(`${earlier}?.textContent.includes('24.9%')`), 'uses only 3 equal-tier slots strictly before the hit');
  assert.match(await js(`${proof('tft-shop-earlier-coverage')}.textContent`), /2 of 3 earlier confirmed rerolls\. 2 other earlier inputs/);
  await js(`${proof('tft-shop-earlier-seek')}.click();true`);
  await until(() => js(`Math.abs(document.querySelector('video').currentTime-12.2)<0.2`), 'jump to first verifiable reroll offer');
  await js(`${panel}.querySelector('input').focus();true`);
  await cdp('Input.insertText', { text: '10' });
  await until(() => js(`${expected}?.textContent==='2 copies' && ${firstHit}?.textContent.includes('87.8%') && ${earlier}?.textContent.includes('65.1%')`), '20 whole-sample slots versus only 10 earlier slots in the manual scenario');
  assert.equal(await js(`${observed}.textContent`), '3 copies');
  await cdp('Input.insertText', { text: '1' });
  await until(() => js(`${expected}?.textContent==='—' && !${firstHit} && ${panel}.querySelector('input').getAttribute('aria-invalid')==='true'`), 'invalid scenario cannot show modeled odds');
  const noPrior = url + '=noPrior';
  await cdp('Page.navigate', { url: noPrior });
  await until(() => js(`location.href===${JSON.stringify(noPrior)} && [...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Shop / Roll-Down (1)')`),'same panel with unread earlier rerolls');
  await button('Shop / Roll-Down (1)');
  await until(() => js(`!!${panel}?.querySelector('select')`), 'shop champion selector without earlier evidence');
  await js(`(() => { const control=${panel}.querySelector('select'); control.value='DA_19_Ahri'; control.dispatchEvent(new Event('change',{bubbles:true})); })()`);
  await until(() => js(`!${earlier} && !!${proof('tft-shop-earlier-no-estimate')}`), 'missing all earlier complete shops never shows 0%');
  console.log('PASS: real Review → Shop distinguishes earlier-hit odds from whole-sample odds, seeks to first verified offer, and suppresses estimates for unread earlier shops.');

  for (const suffix of ['', '&window=standalone']) {
    const levels = fixture + '?plugin=ready&language=en&luck=archiveLevels'+suffix;
    await cdp('Page.navigate', {url:levels});
    await until(() => js(`location.href===${JSON.stringify(levels)} && [...document.querySelectorAll('button')].some(b=>b.textContent.trim()==='Shop / Roll-Down (1)')`), 'level reference shop');
    await button('Shop / Roll-Down (1)');
    const choose = id => js(`document.querySelector('[data-testid=tft-shop-luck-roster] [data-champion-id="'+${JSON.stringify(id)}+'"]').click();true`);
    await until(() => js(`!!${proof('tft-shop-luck-roster')}?.querySelector('button[data-champion-id]')`), 'real lineup picker');
    await choose('DA_Alune19');
    await until(() => js(`${proof('tft-shop-tier-expected')}?.textContent.includes('2 tier-4')`), 'old unpatched archive exposes tier reference');
    assert.match(await js(`${proof('tft-shop-level-odds')}.innerText`),/Lv\. 7 × 4 \(10% per slot\)/);
    assert.match(await js(`${proof('tft-shop-tier-expected')}.innerText`),/0 observed/);
    assert.equal(await js(`!!${proof('tft-shop-level-named')}`),false,'unlock never receives a named estimate');
    assert.match(await js(`${proof('tft-shop-unlock-rule')}.innerText`),/Alune requires an unlock/);
    assert.match(await js(`${proof('tft-shop-level-odds')}.innerText`),/patch unknown/i);
    await choose('DA_Locke19');
    const percent = new Intl.NumberFormat('en',{style:'percent',maximumFractionDigits:1}).format(1-(1-0.1/13)**15);
    await until(() => js(`${earlier}?.textContent.includes(${JSON.stringify(percent)})`),'15 earlier slots, not whole sample');
    assert.match(await js(`${proof('tft-shop-earlier-offer')}.innerText`),/patch unknown/i);
    assert.equal(await js(`!!${proof('tft-shop-level-named')}`),true);
  }
  console.log('PASS: both clip detail and standalone review recover level odds without rescanning, distinguish a tier from an unlocked unit, and use the strictly earlier sample.');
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
