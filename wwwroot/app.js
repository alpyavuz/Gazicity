/* ================= Kooperatif Aidat Takip — Frontend ================= */
const $ = id => document.getElementById(id);
let TOKEN = localStorage.getItem('koop_token') || null;
let ME = null;              // giriş yapan kullanıcı
let CURRENT_TX_USER = null; // Borç/Ödeme Girişi sekmesinde seçili üye

/* ---- yardımcılar ---- */
const fmt = n => (Number(n)||0).toLocaleString('tr-TR',{minimumFractionDigits:2,maximumFractionDigits:2}) + ' ₺';
const fmt0 = n => (Number(n)||0).toLocaleString('tr-TR',{minimumFractionDigits:0,maximumFractionDigits:0}) + ' ₺';
const trDate = s => { if(!s) return '—'; const [y,m,d]=s.split('-'); return `${d}.${m}.${y}`; };
const esc = s => (s??'').toString().replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
function toast(msg, bad=false){
  const t=$('toast'); t.textContent=msg; t.className='toast show'+(bad?' bad':'');
  clearTimeout(t._t); t._t=setTimeout(()=>t.className='toast',2600);
}

/* ---- API çağrısı ---- */
async function api(path, {method='GET', body=null}={}){
  const headers={};
  if(TOKEN) headers['Authorization']='Bearer '+TOKEN;
  if(body){ headers['Content-Type']='application/json'; }
  const res = await fetch(path,{method,headers,body:body?JSON.stringify(body):null});
  if(res.status===401){ logout(); throw new Error('Oturum sona erdi.'); }
  let data=null; try{ data=await res.json(); }catch(e){}
  if(!res.ok) throw new Error((data&&data.error)||('Hata: '+res.status));
  return data;
}
async function apiBlob(path, filename){
  const res=await fetch(path,{headers:TOKEN?{'Authorization':'Bearer '+TOKEN}:{}});
  if(!res.ok){ toast('İndirme başarısız.',true); return; }
  const blob=await res.blob();
  const a=document.createElement('a');
  a.href=URL.createObjectURL(blob); a.download=filename;
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(()=>URL.revokeObjectURL(a.href),1000);
}
async function apiUpload(path, formData){
  const headers={};
  if(TOKEN) headers['Authorization']='Bearer '+TOKEN;
  const res=await fetch(path,{method:'POST',headers,body:formData});
  if(res.status===401){ logout(); throw new Error('Oturum sona erdi.'); }
  let data=null; try{ data=await res.json(); }catch(e){}
  if(!res.ok) throw new Error((data&&data.error)||('Hata: '+res.status));
  return data;
}

/* ================= GİRİŞ / ÇIKIŞ ================= */
async function login(){
  const err=$('loginErr'); err.classList.add('hide');
  try{
    const data=await api('/api/login',{method:'POST',body:{username:$('loginUser').value.trim(),password:$('loginPass').value}});
    TOKEN=data.token; localStorage.setItem('koop_token',TOKEN);
    ME=data.user; $('loginPass').value='';
    showApp();
  }catch(e){ err.textContent=e.message; err.classList.remove('hide'); }
}
function logout(){
  TOKEN=null; ME=null; CURRENT_TX_USER=null;
  localStorage.removeItem('koop_token');
  $('appView').classList.add('hide');
  $('loginView').classList.remove('hide');
  $('loginUser').value=''; $('loginPass').value='';
}

/* ================= UYGULAMA AÇILIŞI ================= */
function showApp(){
  $('loginView').classList.add('hide');
  $('appView').classList.remove('hide');
  document.querySelector('.topbar').classList.toggle('hide', !ME.isAdmin);
  $('adminView').classList.toggle('hide',!ME.isAdmin);
  $('memberView').classList.toggle('hide',ME.isAdmin);
  if(ME.isAdmin){
    $('apAvatar').textContent=initialsOf(ME.name);
    $('apName').textContent=ME.name;
    $('apEmail').textContent=ME.email||'—';
    const now=new Date();
    $('apSyncTime').textContent=String(now.getDate()).padStart(2,'0')+'.'+String(now.getMonth()+1).padStart(2,'0')+'.'+now.getFullYear()+' '+String(now.getHours()).padStart(2,'0')+':'+String(now.getMinutes()).padStart(2,'0');
    switchTab('dashboard'); loadDashboard(); loadTrendChart(); loadUsers(); loadParamList(); loadTxTypes(); loadTxUsers(); loadContactChanges(); loadMailSettings(); loadAiSettings(); loadScheduledBulkDebts(); loadAssignees(); loadCrmTasks(); resetUserForm();
    loadMailTemplates(); loadMembersWithEmail(); loadReceiptSettings();
    loadBackupSettings(); loadGoogleDriveSettings(); loadBackupList();
    loadUnits();
    loadExpenses(); loadCoopDebts(); loadFixedAssets();
  }
  else loadMemberDashboard();
}

/* ================= ÜYE PANELİ ================= */
const MV_THEME_KEY='koop_member_theme';
function initialsOf(name){
  const parts=(name||'').trim().split(/\s+/).filter(Boolean);
  if(parts.length===0) return '—';
  if(parts.length===1) return parts[0].slice(0,2).toUpperCase();
  return (parts[0][0]+parts[parts.length-1][0]).toUpperCase();
}
function applyMemberTheme(theme){
  $('memberView').dataset.theme=theme;
  const dark = theme==='dark';
  $('mThemeIcon').textContent = dark ? '☀' : '☾';
  $('mThemeLabel').textContent = dark ? 'Açık tema' : 'Koyu tema';
  localStorage.setItem(MV_THEME_KEY, theme);
}
function toggleMemberTheme(){
  applyMemberTheme($('memberView').dataset.theme==='dark' ? 'light' : 'dark');
}

async function loadMemberDashboard(){
  $('mName').textContent=ME.name;
  $('mKod').textContent=ME.kod||'—';
  $('mAvatar').textContent=initialsOf(ME.name);
  $('mEmail').value=ME.email||''; $('mPhone').value=ME.phone||''; $('mAddress').value=ME.address||'';
  applyMemberTheme(localStorage.getItem(MV_THEME_KEY) || 'dark');
  const d=await api('/api/me/ledger');
  window._mTotals=d.totals;
  renderMemberStats(d.totals);
  renderMemberLedger(d.rows);
  loadMyUnits();
  loadMyFinance();
}

/* ---- Üye: Kooperatif Mali Bilgileri (daraltılabilir kart) ---- */
const AY_ADLARI_KISA=['Ocak','Şubat','Mart','Nisan','Mayıs','Haziran','Temmuz','Ağustos','Eylül','Ekim','Kasım','Aralık'];
async function loadMyFinance(){
  const [expenses, debts, assets] = await Promise.all([
    api('/api/me/expenses'), api('/api/me/coop-debts'), api('/api/me/fixed-assets')
  ]);
  window._mExpenses=expenses; window._mDebts=debts; window._mAssets=assets;
  renderMyExpenseFilters();
  renderMyExpenseTable();
  renderMyDebtTable();
  renderMyAssetTable();
}
function toggleMyFinance(){
  const body=$('mFinanceBody'), chev=$('mFinanceChevron');
  const open=body.classList.toggle('hide');
  chev.classList.toggle('open', !open);
}
function switchMySub(name){
  document.querySelectorAll('.mv-subtab').forEach(t=>t.classList.toggle('active',t.dataset.msub===name));
  ['gider','borclar','demirbas'].forEach(t=>$('mSub-'+t).classList.toggle('hide',t!==name));
}
function renderMyExpenseFilters(){
  const years=[...new Set((window._mExpenses||[]).map(e=>e.expenseDate.slice(0,4)))].sort().reverse();
  const now=new Date();
  const curYear=String(now.getFullYear());
  if(!years.includes(curYear)) years.unshift(curYear);
  $('mExpYear').innerHTML=years.map(y=>`<option value="${y}">${y}</option>`).join('');
  $('mExpYear').value=curYear;
  $('mExpMonth').innerHTML='<option value="">Tüm Aylar</option>'+AY_ADLARI_KISA.map((a,i)=>`<option value="${String(i+1).padStart(2,'0')}">${a}</option>`).join('');
  $('mExpMonth').value=String(now.getMonth()+1).padStart(2,'0');
}
function renderMyExpenseTable(){
  const y=$('mExpYear').value, m=$('mExpMonth').value;
  const list=(window._mExpenses||[]).filter(e=>{
    const ey=e.expenseDate.slice(0,4), em=e.expenseDate.slice(5,7);
    return e.expenseDate && ey===y && (!m || em===m);
  });
  $('mExpTable').innerHTML=list.map(e=>`
    <tr>
      <td>${trDate(e.expenseDate)}</td>
      <td class="num">${fmt(e.expenseAmount)}</td>
      <td>${esc(e.invoiceNo)||'—'}</td>
      <td>${esc(e.description)||'—'}</td>
    </tr>`).join('') || `<tr><td colspan="4" class="mv-finance-empty">Seçilen dönemde gider kaydı yok.</td></tr>`;
}
function renderMyDebtTable(){
  $('mDebtTable').innerHTML=(window._mDebts||[]).map(d=>`
    <tr>
      <td>${esc(d.creditor)}</td>
      <td>${esc(d.description)||'—'}</td>
      <td class="num">${fmt(d.amount)}</td>
      <td>${trDate(d.updatedAt.slice(0,10))}</td>
    </tr>`).join('') || `<tr><td colspan="4" class="mv-finance-empty">Kayıtlı borç yok.</td></tr>`;
}
function renderMyAssetTable(){
  $('mAssetTable').innerHTML=(window._mAssets||[]).map(a=>`
    <tr>
      <td>${esc(a.name)}</td>
      <td class="num">${a.quantity}</td>
      <td>${trDate(a.purchaseDate)}</td>
      <td class="num">${fmt(a.purchaseAmount)}</td>
    </tr>`).join('') || `<tr><td colspan="4" class="mv-finance-empty">Kayıtlı demirbaş yok.</td></tr>`;
}
async function loadMyUnits(){
  const units=await api('/api/me/units');
  if(units.length===0){ $('mUnitsList').innerHTML=''; return; }
  $('mUnitsList').innerHTML=units.map((u,i)=>`
    <section class="mv-card" style="margin-bottom:16px">
      <div class="mv-card-head"><span class="mv-head-chip">⌂</span><h3>Daire Bilgilerim${units.length>1?' — '+esc(u.blokDaire):''}</h3></div>
      <div class="mv-cards">
        <div class="mv-stat">
          <div class="mv-stat-bar" style="background:linear-gradient(90deg,#4f7cf0,#3a5fd6)"></div>
          <div class="mv-stat-head">
            <div class="mv-stat-chip" style="background:rgba(79,124,240,.16)">⌂</div>
            <div class="mv-stat-label">Blok Daire</div>
          </div>
          <div class="mv-stat-value" style="color:#4f7cf0">${esc(u.blokDaire)}</div>
          <div class="mv-stat-note">Blok / daire bilgisi</div>
        </div>
        <div class="mv-stat">
          <div class="mv-stat-bar" style="background:linear-gradient(90deg,#8a6ff0,#6f4fd6)"></div>
          <div class="mv-stat-head">
            <div class="mv-stat-chip" style="background:rgba(138,111,240,.16)">#</div>
            <div class="mv-stat-label">Oda Sayısı</div>
          </div>
          <div class="mv-stat-value" style="color:#8a6ff0">${esc(u.roomCount)}</div>
          <div class="mv-stat-note">Daire tipi</div>
        </div>
        <div class="mv-stat">
          <div class="mv-stat-bar" style="background:linear-gradient(90deg,#e39238,#d47f22)"></div>
          <div class="mv-stat-head">
            <div class="mv-stat-chip" style="background:rgba(227,146,56,.15)">□</div>
            <div class="mv-stat-label">m²</div>
          </div>
          <div class="mv-stat-value" style="color:#e39238">${u.m2!=null?u.m2:'—'}</div>
          <div class="mv-stat-note">Brüt/net alan</div>
        </div>
        <div class="mv-stat">
          <div class="mv-stat-bar" style="background:linear-gradient(90deg,#5aa84a,#4a9a3a)"></div>
          <div class="mv-stat-head">
            <div class="mv-stat-chip" style="background:rgba(90,168,74,.16)">₺</div>
            <div class="mv-stat-label">Daire Fiyatı (2022)</div>
          </div>
          <div class="mv-stat-value" style="color:#5aa84a">${u.price2022!=null?fmt(u.price2022):'—'}</div>
          <div class="mv-stat-note">2022 yılı değeri</div>
        </div>
      </div>
    </section>`).join('');
}
async function saveMyContact(){
  const msg=$('mContactMsg');
  const body={email:$('mEmail').value.trim(), phone:$('mPhone').value.trim(), address:$('mAddress').value.trim()};
  try{
    const r=await api('/api/me/contact',{method:'PUT',body});
    ME.email=body.email; ME.phone=body.phone; ME.address=body.address;
    msg.innerHTML = r.changed
      ? '<span class="mv-check">✓</span> Bilgileriniz kaydedildi'
      : '<span class="muted">Değişiklik yok.</span>';
    if(r.changed) toast('İletişim bilgileriniz güncellendi.');
  }catch(e){ msg.innerHTML=''; toast(e.message,true); }
}
function renderMemberStats(t){
  const ratio = t.borc>0.005 ? t.odeme/t.borc*100 : null;
  const ratioTier = ratio==null?{c:'#8a94a3',bg:'rgba(138,148,163,.14)'}:ratio>=100?{c:'#5aa84a',bg:'rgba(90,168,74,.16)'}:ratio>=50?{c:'#e0b84a',bg:'rgba(224,184,74,.15)'}:{c:'#f0655a',bg:'rgba(240,101,90,.14)'};
  const cards=[
    {label:'Toplam Borç', value:fmt(t.borc), icon:'▲', note:'Tahakkuk eden aidat + ek gider',
      color:'#f0655a', chip:'rgba(240,101,90,.14)'},
    {label:'Toplam Ödeme', value:fmt(t.odeme), icon:'▼', note:'Tahsil edilen ödemeler',
      color:'#5aa84a', chip:'rgba(90,168,74,.16)'},
    {label:'Toplam Faiz', value:fmt(t.faiz), icon:'%', note:'Gecikme faizi',
      color:'#e39238', chip:'rgba(227,146,56,.15)'},
    {label:'Kalan Bakiye', value:fmt(t.bakiye), icon:'=', note: t.bakiye>0.005?'Ödenmesi gereken tutar':'Bakiye kapalı',
      color: t.bakiye>0.005?'#f0655a':'#5aa84a', chip: t.bakiye>0.005?'rgba(240,101,90,.14)':'rgba(90,168,74,.16)'},
    {label:'Ödeme Oranı', value: ratio==null?'—':'%'+ratio.toLocaleString('tr-TR',{minimumFractionDigits:1,maximumFractionDigits:1}), icon:'✓',
      note:'Borcun ödenen yüzdesi', color:ratioTier.c, chip:ratioTier.bg}
  ];
  $('mStats').innerHTML=cards.map(c=>`
    <div class="mv-stat">
      <div class="mv-stat-bar" style="background:${c.color}"></div>
      <div class="mv-stat-head">
        <div class="mv-stat-chip" style="background:${c.chip};color:${c.color}">${c.icon}</div>
        <div class="mv-stat-label">${c.label}</div>
      </div>
      <div class="mv-stat-value" style="color:${c.color}">${c.value}</div>
      <div class="mv-stat-note">${c.note}</div>
    </div>`).join('');
}
function renderMemberLedger(rows){
  $('mRowCount').textContent = rows.length + ' hareket';
  if(!rows||rows.length===0){
    $('mLedger').innerHTML=`<tr><td colspan="9" class="muted" style="text-align:center;padding:1.5rem">Henüz hareket yok.</td></tr>`;
    $('mLedgerFoot').innerHTML='';
    return;
  }
  $('mLedger').innerHTML=rows.map(r=>`
    <tr>
      <td class="mv-sticky">${trDate(r.date)}</td>
      <td><span class="mv-tag ${r.kind}"><span class="mv-tag-dot"></span>${r.kind==='borc'?'Borç':r.kind==='odeme'?'Ödeme':'Faiz'}</span></td>
      <td>${esc(r.type)||'—'}</td>
      <td class="mv-desc">${esc(r.desc)||'—'}</td>
      <td class="num" style="color:${r.borc?'#f0655a':'inherit'}">${r.borc?fmt(r.borc):'—'}</td>
      <td class="num" style="color:${r.odeme?'#5aa84a':'inherit'}">${r.odeme?fmt(r.odeme):'—'}</td>
      <td class="num" style="color:${r.faiz?'#e39238':'inherit'}">${r.faiz?fmt(r.faiz):'—'}</td>
      <td class="num"><b>${fmt(r.bal)}</b></td>
      <td>${r.kind==='odeme'&&r.txId?`<button class="mv-receipt-btn" data-act="mreceipt" data-id="${r.txId}">Makbuz ⤓</button>`:''}</td>
    </tr>`).join('');

  const t=rows.reduce((a,r)=>({borc:a.borc+(r.borc||0), odeme:a.odeme+(r.odeme||0), faiz:a.faiz+(r.faiz||0)}), {borc:0,odeme:0,faiz:0});
  $('mLedgerFoot').innerHTML=`
    <tr>
      <td class="mv-sticky" colspan="4">TOPLAM</td>
      <td class="num" style="color:#f0655a">${fmt(t.borc)}</td>
      <td class="num" style="color:#5aa84a">${fmt(t.odeme)}</td>
      <td class="num" style="color:#e39238">${fmt(t.faiz)}</td>
      <td class="num">${fmt(rows[rows.length-1].bal)}</td>
      <td></td>
    </tr>`;
}

/* ================= ADMIN: DASHBOARD ================= */
const AY_ADLARI=['Ocak','Şubat','Mart','Nisan','Mayıs','Haziran','Temmuz','Ağustos','Eylül','Ekim','Kasım','Aralık'];
function apStatCards(container, cards){
  container.innerHTML=cards.map(c=>`
    <div class="ap-stat-card">
      <div class="ap-stat-accent" style="background:${c.color}"></div>
      <div class="ap-stat-label">${c.label}</div>
      <div class="ap-stat-value" style="color:${c.color}">${c.value}</div>
      ${c.sub?`<div class="ap-stat-sub">${c.sub}</div>`:''}
    </div>`).join('');
}
async function loadDashboard(){
  const d=await api('/api/dashboard');
  const now=new Date();
  $('apDashSub').textContent=`Kooperatifin güncel mali durumu — ${AY_ADLARI[now.getMonth()]} ${now.getFullYear()}`;
  apStatCards($('dashStats'), [
    {label:'Toplam Üye Sayısı', value:d.memberCount, color:'#e6e9ef'},
    {label:'Toplam Borç', value:fmt0(d.totalDebt), sub:'tahakkuk eden', color:'#f0655a'},
    {label:'Toplam Ödeme', value:fmt0(d.totalPayment), sub:'tahsil edilen', color:'#5aa84a'},
    {label:'Bu Ay Yapılan Ödemeler', value:fmt0(d.monthlyPayment), sub:AY_ADLARI[now.getMonth()]+' '+now.getFullYear(), color:'#5aa84a'},
    {label:'Kalan Borç', value:fmt0(d.remainingDebt), sub:'tahsil edilecek', color:d.remainingDebt>0.005?'#f0655a':'#5aa84a'},
    {label:'Toplam Faiz Alacağı', value:fmt0(d.totalInterest), sub:'gecikme faizi', color:'#e39238'},
    {label:'Kalan Bakiye', value:fmt0(d.remainingBalance), sub:'net durum', color:d.remainingBalance>0.005?'#f0655a':'#5aa84a'},
    {label:'Son Ödeme Tarihi', value:d.lastPaymentDate?trDate(d.lastPaymentDate):'—', sub:'en son yapılan ödeme', color:'#5aa84a'},
    {label:'Son Toplu Borçlandırma Tarihi', value:d.lastBulkDebtDate?trDate(d.lastBulkDebtDate):'—', sub:'en son toplu aidat borcu', color:'#e6e9ef'}
  ]);
}

/* ================= GENEL BAKIŞ: BORÇ ÖZET GRAFİĞİ (çizgi grafik, kümülatif) ================= */
async function loadTrendChart(){
  try{
    const data=await api('/api/dashboard/trend');
    renderTrendChart(data);
  }catch(e){ $('debtChartWrap').innerHTML=`<div class="dc-empty">Grafik yüklenemedi: ${esc(e.message)}</div>`; }
}

function dcNumOnly(n){ return (Number(n)||0).toLocaleString('tr-TR',{maximumFractionDigits:0}); }
function dcNiceMax(v){
  if(!(v>0)) return 1;
  const magnitude=Math.pow(10, Math.floor(Math.log10(v)));
  const residual=v/magnitude;
  let niceResidual;
  if(residual>5) niceResidual=10; else if(residual>2) niceResidual=5; else if(residual>1) niceResidual=2; else niceResidual=1;
  return niceResidual*magnitude;
}
function dcTooltip(){
  let t=$('dcTooltip');
  if(!t){ t=document.createElement('div'); t.id='dcTooltip'; t.className='dc-tooltip'; t.style.display='none'; document.body.appendChild(t); }
  return t;
}
function dcMonthLabel(mk, full){
  const [y,m]=mk.split('-');
  const idx=Number(m)-1;
  return full ? `${AY_ADLARI[idx]} ${y}` : `${AY_ADLARI[idx].slice(0,3)} '${y.slice(2)}`;
}

function renderTrendChart(data){
  dcTooltip().style.display='none';
  const wrap=$('debtChartWrap');
  const hasData = data.some(d=>d.borc>0||d.odeme>0||Math.abs(d.kalan)>0.005);
  if(!data.length || !hasData){
    wrap.innerHTML=`<div class="dc-empty">Henüz görüntülenecek borç/ödeme kaydı yok.</div>`;
    return;
  }

  const leftPad=92, rightPad=20, topPad=20, botPad=40;
  const chartW=Math.max(wrap.clientWidth||900, 560);
  const chartH=340;
  const plotW=chartW-leftPad-rightPad;
  const plotH=chartH-topPad-botPad;

  const allVals=data.flatMap(d=>[d.borc,d.odeme,d.kalan]);
  const maxV=Math.max(...allVals, 1);
  const minV=Math.min(0, ...allVals);
  const niceMax=dcNiceMax(maxV);
  const niceMin=minV<0 ? -dcNiceMax(-minV) : 0;
  const range=(niceMax-niceMin)||1;
  const tickCount=5;

  const xAt=i=> leftPad + (data.length===1 ? plotW/2 : (i/(data.length-1))*plotW);
  const yAt=v=> topPad + plotH - ((v-niceMin)/range)*plotH;

  let svg=`<svg width="${chartW}" height="${chartH}" viewBox="0 0 ${chartW} ${chartH}">`;
  for(let i=0;i<=tickCount;i++){
    const val=niceMin+range*i/tickCount;
    const y=yAt(val);
    svg+=`<line class="dc-grid-line" x1="${leftPad}" y1="${y}" x2="${chartW-rightPad}" y2="${y}"/>`;
    svg+=`<text class="dc-ylabel" x="${leftPad-10}" y="${y+4}" text-anchor="end">${dcNumOnly(val)}</text>`;
  }
  if(niceMin<0){
    const y0=yAt(0);
    svg+=`<line class="dc-axis-line" x1="${leftPad}" y1="${y0}" x2="${chartW-rightPad}" y2="${y0}"/>`;
  }
  svg+=`<line class="dc-axis-line" x1="${leftPad}" y1="${topPad}" x2="${leftPad}" y2="${topPad+plotH}"/>`;
  svg+=`<line class="dc-axis-line" x1="${leftPad}" y1="${topPad+plotH}" x2="${chartW-rightPad}" y2="${topPad+plotH}"/>`;

  const labelStep=Math.max(1, Math.ceil(data.length/9));
  data.forEach((d,i)=>{
    if(i%labelStep===0 || i===data.length-1)
      svg+=`<text class="dc-xlabel" x="${xAt(i)}" y="${topPad+plotH+24}" text-anchor="middle">${dcMonthLabel(d.month)}</text>`;
  });

  const series=[
    {key:'borc', color:'var(--ap-blue)'},
    {key:'odeme', color:'var(--ap-green)'},
    {key:'kalan', color:'var(--ap-red)'}
  ];
  series.forEach(s=>{
    const pts=data.map((d,i)=>`${xAt(i)},${yAt(d[s.key])}`).join(' ');
    svg+=`<polyline class="dc-line" points="${pts}" fill="none" stroke="${s.color}"/>`;
  });

  svg+=`<g id="dcCrosshair" style="display:none">
    <line id="dcCrossLine" class="dc-crosshair-line" x1="0" y1="${topPad}" x2="0" y2="${topPad+plotH}"/>
    ${series.map(s=>`<circle class="dc-dot" data-key="${s.key}" r="4.5" fill="${s.color}"/>`).join('')}
  </g>`;
  svg+=`<rect id="dcHoverArea" x="${leftPad}" y="${topPad}" width="${plotW}" height="${plotH}" fill="transparent"/>`;
  svg+=`</svg>`;
  wrap.innerHTML=svg;

  const tooltip=dcTooltip();
  const svgEl=wrap.querySelector('svg');
  const hoverArea=wrap.querySelector('#dcHoverArea');
  const crosshair=wrap.querySelector('#dcCrosshair');
  const crossLine=wrap.querySelector('#dcCrossLine');
  const dots={}; wrap.querySelectorAll('.dc-dot').forEach(d=>dots[d.dataset.key]=d);

  hoverArea.addEventListener('mousemove', e=>{
    const rect=svgEl.getBoundingClientRect();
    const scaleX=chartW/rect.width;
    const mx=(e.clientX-rect.left)*scaleX;
    let idx=Math.round(((mx-leftPad)/plotW)*(data.length-1));
    idx=Math.max(0, Math.min(data.length-1, idx));
    const d=data[idx];
    const x=xAt(idx);
    crosshair.style.display='block';
    crossLine.setAttribute('x1',x); crossLine.setAttribute('x2',x);
    series.forEach(s=>{ dots[s.key].setAttribute('cx',x); dots[s.key].setAttribute('cy',yAt(d[s.key])); });

    tooltip.style.display='block';
    tooltip.innerHTML=`<div class="dc-tt-title">${dcMonthLabel(d.month,true)}</div>
      <div class="dc-tt-row"><i style="background:var(--ap-blue)"></i>Toplam Borç: ${fmt(d.borc)}</div>
      <div class="dc-tt-row"><i style="background:var(--ap-green)"></i>Toplam Ödeme: ${fmt(d.odeme)}</div>
      <div class="dc-tt-row"><i style="background:var(--ap-red)"></i>Kalan Borç (Faiz Dahil): ${fmt(d.kalan)}</div>`;
    const ttW=tooltip.offsetWidth;
    const overflowsRight=(e.clientX+14+ttW)>window.innerWidth;
    tooltip.style.left=(overflowsRight?(e.clientX-14-ttW):(e.clientX+14))+'px';
    tooltip.style.top=(e.clientY+14)+'px';
  });
  hoverArea.addEventListener('mouseleave', ()=>{
    crosshair.style.display='none';
    tooltip.style.display='none';
  });
}

/* ================= ADMIN: CRM / GÖREVLER ================= */
const PRIORITY_LABELS={cok_onemli:'Çok Önemli', onemli:'Önemli', zaman_bagimsiz:'Zaman Bağımsız'};
const PRIORITY_RANK={cok_onemli:0, onemli:1, zaman_bagimsiz:2};
function crmSortTasks(list){
  return list.slice().sort((a,b)=>
    (b.isMine-a.isMine) ||
    (PRIORITY_RANK[a.priority]-PRIORITY_RANK[b.priority]) ||
    ((a.dueDate||'9999-99-99').localeCompare(b.dueDate||'9999-99-99')));
}

/* ---- Görevlendirilenler (Parametreler) ---- */
async function loadAssignees(){
  const list=await api('/api/crm-assignees');
  window._assignees=list;
  renderAssigneeList();
  renderAssigneeUserOptions();
  renderTaskAssigneeOptions();
}
function renderAssigneeUserOptions(){
  const users=window._users||[];
  $('assigneeUser').innerHTML='<option value="">— Yok —</option>'+
    users.map(u=>`<option value="${u.id}">${esc(u.name)}${u.kod?' ('+esc(u.kod)+')':''}</option>`).join('');
}
function renderAssigneeList(){
  const list=window._assignees||[];
  $('assigneeList').innerHTML=list.map(a=>`
    <tr>
      <td><span class="ap-assignee-dot" style="background:${esc(a.color)}"></span></td>
      <td style="font-weight:500">${esc(a.name)}</td>
      <td class="ap-muted">${a.userName?esc(a.userName)+(a.userKod?' ('+esc(a.userKod)+')':''):'—'}</td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-edit" data-act="edit" data-id="${a.id}">Düzenle</button>
          <button class="ap-act-del" data-act="del" data-id="${a.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="4" class="muted" style="text-align:center;padding:1.2rem">Henüz görevlendirilen tanımlanmadı.</td></tr>`;
}
async function saveAssignee(){
  const id=$('assigneeEditId').value;
  const body={name:$('assigneeName').value.trim(), color:$('assigneeColor').value, userId:$('assigneeUser').value?Number($('assigneeUser').value):null};
  if(!body.name){ $('assigneeErr').textContent='Ad zorunludur.'; $('assigneeErr').classList.remove('hide'); return; }
  try{
    if(id) await api('/api/crm-assignees/'+id,{method:'PUT',body});
    else await api('/api/crm-assignees',{method:'POST',body});
    $('assigneeErr').classList.add('hide');
    resetAssigneeForm();
    loadAssignees();
    toast(id?'Görevlendirilen güncellendi.':'Görevlendirilen eklendi.');
  }catch(e){ $('assigneeErr').textContent=e.message; $('assigneeErr').classList.remove('hide'); }
}
function editAssignee(id){
  const a=(window._assignees||[]).find(x=>x.id===id);
  if(!a) return;
  $('assigneeEditId').value=a.id;
  $('assigneeName').value=a.name;
  $('assigneeColor').value=a.color;
  $('assigneeUser').value=a.userId||'';
  $('assigneeSaveBtn').textContent='Güncelle';
  $('assigneeCancelBtn').classList.remove('hide');
}
function resetAssigneeForm(){
  $('assigneeEditId').value='';
  $('assigneeName').value=''; $('assigneeColor').value='#4f7cf0'; $('assigneeUser').value='';
  $('assigneeSaveBtn').textContent='Ekle';
  $('assigneeCancelBtn').classList.add('hide');
}
async function delAssignee(id){
  if(!confirm('Bu görevlendirileni silmek istediğinize emin misiniz? Kendisine atanmış görevler ilişkisiz kalır.')) return;
  try{ await api('/api/crm-assignees/'+id,{method:'DELETE'}); loadAssignees(); loadCrmTasks(); toast('Görevlendirilen silindi.'); }
  catch(e){ toast(e.message,true); }
}

/* ---- Görevler ---- */
async function loadCrmTasks(){
  try{
    const list=await api('/api/crm-tasks');
    window._crmTasks=list;
    renderTaskList();
    renderDashCrm();
  }catch(e){ /* henüz giriş yapılmadıysa sessiz geç */ }
}
function renderTaskAssigneeOptions(){
  const list=window._assignees||[];
  const opts=list.map(a=>`<option value="${a.id}">${esc(a.name)}</option>`).join('');
  $('taskAssignee').innerHTML='<option value="">— Seçin —</option>'+opts;
  $('taskFilterAssignee').innerHTML='<option value="">Tüm Görevlendirilenler</option>'+opts;
}
function taskMatchesFilters(t){
  const q=normTr($('taskSearch').value.trim());
  if(q && !normTr(t.title).includes(q) && !normTr(t.description||'').includes(q)) return false;
  const fa=$('taskFilterAssignee').value; if(fa && String(t.assigneeId)!==fa) return false;
  const fp=$('taskFilterPriority').value; if(fp && t.priority!==fp) return false;
  const fs=$('taskFilterStatus').value; if(fs && t.status!==fs) return false;
  if($('taskOnlyMine').checked && !t.isMine) return false;
  return true;
}
function renderTaskList(){
  const all=window._crmTasks||[];
  const filtered=crmSortTasks(all.filter(taskMatchesFilters));
  const today=new Date().toISOString().slice(0,10);
  $('taskList').innerHTML=filtered.map(t=>{
    const overdue=t.dueDate && t.dueDate<today && t.status==='acik';
    return `<tr class="${t.isMine?'ap-task-mine':''} ${overdue?'ap-task-overdue':''}" data-id="${t.id}">
      <td><span class="ap-prio ap-prio-${t.priority}">${esc(PRIORITY_LABELS[t.priority]||t.priority)}</span></td>
      <td style="font-weight:500">${esc(t.title)}</td>
      <td>${t.assigneeName?`<span class="ap-assignee-chip"><span class="ap-assignee-dot" style="background:${esc(t.assigneeColor||'#8a94a3')}"></span>${esc(t.assigneeName)}</span>`:'<span class="ap-muted">—</span>'}</td>
      <td class="ap-mono">${t.dueDate?trDate(t.dueDate):'—'}</td>
      <td>${t.status==='acik'?'<span class="ap-task-status-acik">Açık</span>':'<span class="ap-task-status-kapali">Kapalı</span>'}</td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-entry" data-act="toggle" data-id="${t.id}">${t.status==='acik'?'Kapat':'Yeniden Aç'}</button>
          <button class="ap-act-edit" data-act="edit" data-id="${t.id}">Düzenle</button>
          <button class="ap-act-del" data-act="del" data-id="${t.id}">Sil</button>
        </div>
      </td>
    </tr>`;
  }).join('') || `<tr><td colspan="6" class="muted" style="text-align:center;padding:1.2rem">Filtreyle eşleşen görev yok.</td></tr>`;
}
async function saveTask(){
  const id=$('taskEditId').value;
  const body={
    title:$('taskTitle').value.trim(),
    description:$('taskDesc').value.trim(),
    priority:$('taskPriority').value,
    assigneeId:$('taskAssignee').value?Number($('taskAssignee').value):null,
    dueDate:$('taskDate').value||null,
    status: id ? ((window._crmTasks||[]).find(t=>String(t.id)===String(id))||{}).status||'acik' : 'acik'
  };
  if(!body.title){ $('taskErr').textContent='Başlık zorunludur.'; $('taskErr').classList.remove('hide'); return; }
  if(!body.assigneeId){ $('taskErr').textContent='Görevlendirilen seçimi zorunludur.'; $('taskErr').classList.remove('hide'); return; }
  try{
    let taskId=id;
    if(id) await api('/api/crm-tasks/'+id,{method:'PUT',body});
    else { const r=await api('/api/crm-tasks',{method:'POST',body}); taskId=r.id; }
    $('taskErr').classList.add('hide');
    await loadCrmTasks();
    toast(id?'Görev güncellendi.':'Görev eklendi.');
    editTask(Number(taskId));
  }catch(e){ $('taskErr').textContent=e.message; $('taskErr').classList.remove('hide'); }
}
function editTask(id){
  const t=(window._crmTasks||[]).find(x=>x.id===id);
  if(!t) return;
  $('taskEditId').value=t.id;
  $('taskTitle').value=t.title;
  $('taskDesc').value=t.description||'';
  $('taskPriority').value=t.priority;
  $('taskAssignee').value=t.assigneeId||'';
  $('taskDate').value=t.dueDate||'';
  $('taskFormTitle').textContent='Görevi Düzenle';
  $('taskSaveBtn').textContent='Güncelle';
  $('taskCancelBtn').classList.remove('hide');
  $('taskFilesPanel').classList.remove('hide');
  loadTaskFiles(t.id);
  $('taskFormTitle').scrollIntoView({behavior:'smooth', block:'center'});
}
function resetTaskForm(){
  $('taskEditId').value='';
  $('taskTitle').value=''; $('taskDesc').value=''; $('taskPriority').value='onemli';
  $('taskAssignee').value=''; $('taskDate').value='';
  $('taskFormTitle').textContent='Görev Ekle';
  $('taskSaveBtn').textContent='Görevi Kaydet';
  $('taskCancelBtn').classList.add('hide');
  $('taskFilesPanel').classList.add('hide');
  $('taskFilesList').innerHTML='';
  $('taskErr').classList.add('hide');
}
async function toggleTaskStatus(id){
  const t=(window._crmTasks||[]).find(x=>x.id===id);
  if(!t) return;
  const body={title:t.title, description:t.description, priority:t.priority, assigneeId:t.assigneeId, dueDate:t.dueDate, status: t.status==='acik'?'kapali':'acik'};
  try{ await api('/api/crm-tasks/'+id,{method:'PUT',body}); loadCrmTasks(); toast(body.status==='kapali'?'Görev kapatıldı.':'Görev yeniden açıldı.'); }
  catch(e){ toast(e.message,true); }
}
async function delTask(id){
  if(!confirm('Bu görevi silmek istediğinize emin misiniz? Ekli dosyalar da silinir.')) return;
  try{
    await api('/api/crm-tasks/'+id,{method:'DELETE'});
    if(String($('taskEditId').value)===String(id)) resetTaskForm();
    loadCrmTasks();
    toast('Görev silindi.');
  }catch(e){ toast(e.message,true); }
}

/* ---- Görev dosyaları ---- */
function fmtFileSize(n){
  n=Number(n)||0;
  if(n<1024) return n+' B';
  if(n<1024*1024) return (n/1024).toFixed(1)+' KB';
  return (n/1024/1024).toFixed(1)+' MB';
}
async function loadTaskFiles(taskId){
  try{
    const list=await api('/api/crm-tasks/'+taskId+'/files');
    window._taskFiles=list;
    renderTaskFilesList();
  }catch(e){ $('taskFilesList').innerHTML=`<div class="ap-file-empty">Dosyalar yüklenemedi.</div>`; }
}
function renderTaskFilesList(){
  const list=window._taskFiles||[];
  if(list.length===0){ $('taskFilesList').innerHTML=`<div class="ap-file-empty">Henüz dosya eklenmedi.</div>`; return; }
  $('taskFilesList').innerHTML=list.map(f=>`
    <div class="ap-file-item">
      <a href="#" data-act="dl" data-id="${f.id}">📎 ${esc(f.name)} <span class="ap-muted">(${fmtFileSize(f.size)})</span></a>
      <button class="ap-act-del" data-act="delfile" data-id="${f.id}">Sil</button>
    </div>`).join('');
}
async function uploadTaskFile(){
  const taskId=$('taskEditId').value;
  const input=$('taskFileInput');
  const file=input.files[0];
  if(!taskId){ toast('Önce görevi kaydedin.',true); return; }
  if(!file){ toast('Bir dosya seçin.',true); return; }
  const btn=$('taskFileUploadBtn'); btn.disabled=true; btn.textContent='Yükleniyor...';
  try{
    const fd=new FormData(); fd.append('file', file);
    await apiUpload('/api/crm-tasks/'+taskId+'/files', fd);
    input.value='';
    loadTaskFiles(taskId);
    toast('Dosya eklendi.');
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.textContent='Dosya Ekle'; }
}
async function downloadTaskFile(fileId){
  const headers=TOKEN?{'Authorization':'Bearer '+TOKEN}:{};
  const res=await fetch('/api/crm-tasks/files/'+fileId,{headers});
  if(!res.ok){ toast('Dosya indirilemedi.',true); return; }
  const disp=res.headers.get('Content-Disposition')||'';
  const m=disp.match(/filename\*?=(?:UTF-8'')?"?([^";]+)"?/i);
  const filename=m?decodeURIComponent(m[1]):'dosya';
  const blob=await res.blob();
  const a=document.createElement('a'); a.href=URL.createObjectURL(blob); a.download=filename;
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(()=>URL.revokeObjectURL(a.href),1000);
}
async function deleteTaskFile(fileId){
  if(!confirm('Bu dosya silinsin mi?')) return;
  const taskId=$('taskEditId').value;
  try{ await api('/api/crm-tasks/files/'+fileId,{method:'DELETE'}); loadTaskFiles(taskId); toast('Dosya silindi.'); }
  catch(e){ toast(e.message,true); }
}

/* ---- Genel Bakış: Açık Görevler widget'ı ---- */
function renderDashCrm(){
  const open=crmSortTasks((window._crmTasks||[]).filter(t=>t.status==='acik'));
  $('dashCrmCard').hidden=open.length===0;
  if(open.length===0) return;
  const today=new Date().toISOString().slice(0,10);
  $('dashCrmTable').innerHTML=open.slice(0,12).map(t=>{
    const overdue=t.dueDate && t.dueDate<today;
    const color=t.assigneeColor||'#8a94a3';
    return `<tr>
      <td style="border-left:4px solid ${esc(color)};padding-left:12px"><span class="ap-prio ap-prio-${t.priority}">${esc(PRIORITY_LABELS[t.priority]||t.priority)}</span></td>
      <td style="font-weight:500">${esc(t.title)}</td>
      <td>${t.assigneeName?`<span class="ap-assignee-chip"><span class="ap-assignee-dot" style="background:${esc(color)}"></span>${esc(t.assigneeName)}</span>`:'<span class="ap-muted">—</span>'}</td>
      <td class="ap-mono" style="${overdue?'color:#f0655a;font-weight:600':''}">${t.dueDate?trDate(t.dueDate):'—'}</td>
    </tr>`;
  }).join('');
}

/* ================= SEKMELER ================= */
function switchTab(name){
  document.querySelectorAll('.ap-navitem').forEach(t=>t.classList.toggle('active',t.dataset.tab===name));
  ['dashboard','crm','uyeler','giris','toplu','topluodeme','bankaodeme','eposta','yedekleme','daireler','gider','borclar','demirbas','param','degisiklik'].forEach(t=>$('tab-'+t).classList.toggle('hide',t!==name));
}
function switchSubtab(name){
  document.querySelectorAll('.ap-subtab').forEach(t=>t.classList.toggle('active',t.dataset.subtab===name));
  ['gonder','sablon','makbuz'].forEach(t=>$('sub-'+t).classList.toggle('hide',t!==name));
}

/* ================= ADMIN: ÜYELER ================= */
function normTr(s){ return (s??'').toString().toLocaleLowerCase('tr-TR'); }

async function loadUsers(){
  const users=await api('/api/users');
  window._users=users;
  const adminCount=users.filter(u=>u.isAdmin).length;
  $('memberCountLabel').textContent=`${users.length} kayıtlı üye · ${adminCount} yönetici`;
  renderUserTable();
  renderUnitUserOptions();
  if($('assigneeUser')) renderAssigneeUserOptions();
}
function renderUserTable(){
  const q=normTr($('userSearch').value.trim());
  const users=(window._users||[]).filter(u=>!q ||
    normTr(u.kod).includes(q) || normTr(u.name).includes(q) || normTr(u.username).includes(q));
  $('userTable').innerHTML=users.map(u=>`
    <tr>
      <td>${esc(u.kod)||'—'}</td>
      <td style="font-weight:500">${esc(u.name)}</td>
      <td class="ap-mono" style="font-size:12.5px;color:var(--ap-muted)">${esc(u.username)}</td>
      <td>${u.isAdmin?'<span class="ap-role-admin">Yönetici</span>':'<span class="ap-role-member">Üye</span>'}</td>
      <td class="num ap-mono" style="font-weight:600;color:${u.balance==null?'var(--ap-muted)':(u.balance>0.005?'#f0655a':'#5aa84a')}">${u.balance==null?'—':fmt(u.balance)}</td>
      <td class="num ap-mono" style="font-weight:600;color:${dcRatioColor(u.paymentRatio)}">${u.paymentRatio==null?'—':'%'+u.paymentRatio.toLocaleString('tr-TR',{minimumFractionDigits:1,maximumFractionDigits:1})}</td>
      <td class="num">
        <div class="ap-actioncell">
          ${u.isAdmin?'':`<button class="ap-act-entry" data-act="tx" data-id="${u.id}">İşlem</button>`}
          <button class="ap-act-edit" data-act="edit" data-id="${u.id}">Düzenle</button>
          <button class="ap-act-del" data-act="del" data-id="${u.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="7" class="muted" style="text-align:center;padding:1.2rem">${q?'Eşleşen üye yok.':'Üye yok.'}</td></tr>`;
}
function dcRatioColor(r){
  if(r==null) return 'var(--ap-muted)';
  if(r>=100) return '#5aa84a';
  if(r>=50) return '#e0b84a';
  return '#f0655a';
}

async function saveUser(){
  const id=$('editUserId').value;
  const body={
    kod:$('fKod').value.trim(), name:$('fName').value.trim(), email:$('fEmail').value.trim(),
    username:$('fUser').value.trim(), password:$('fPass').value, isAdmin:$('fAdmin').checked,
    phone:$('fPhone').value.trim(), address:$('fAddress').value.trim()
  };
  if(!body.name||!body.username){ toast('Ad ve kullanıcı adı zorunludur.',true); return; }
  if(!id && !body.password){ toast('Yeni üye için şifre zorunludur.',true); return; }
  try{
    if(id) await api('/api/users/'+id,{method:'PUT',body});
    else   await api('/api/users',{method:'POST',body});
    toast(id?'Üye güncellendi.':'Üye eklendi.');
    resetUserForm(); loadUsers(); loadTxUsers();
  }catch(e){ toast(e.message,true); }
}
function editUser(id){
  const u=(window._users||[]).find(x=>x.id==id); if(!u) return;
  $('editUserId').value=u.id;
  $('fKod').value=u.kod||''; $('fName').value=u.name||''; $('fEmail').value=u.email||'';
  $('fPhone').value=u.phone||''; $('fAddress').value=u.address||'';
  $('fUser').value=u.username||''; $('fPass').value=''; $('fAdmin').checked=!!u.isAdmin;
  $('userFormTitle').textContent='Üyeyi Düzenle';
  $('passHint').textContent='(boş bırakılırsa değişmez)';
  window.scrollTo({top:0,behavior:'smooth'});
}
function resetUserForm(){
  $('editUserId').value=''; $('fKod').value=''; $('fName').value=''; $('fEmail').value='';
  $('fPhone').value=''; $('fAddress').value='';
  $('fUser').value=''; $('fPass').value=''; $('fAdmin').checked=false;
  $('userFormTitle').textContent='Yeni Üye Ekle'; $('passHint').textContent='';
}
let DELETE_TARGET=null;
function delUser(id){
  const u=(window._users||[]).find(x=>x.id==id); if(!u) return;
  DELETE_TARGET=u.id;
  $('deleteModalName').textContent=u.name;
  $('deleteModal').classList.remove('hide');
}
async function confirmDeleteUser(){
  const id=DELETE_TARGET; $('deleteModal').classList.add('hide'); if(!id) return;
  try{ await api('/api/users/'+id,{method:'DELETE'}); toast('Üye silindi.'); loadUsers(); loadTxUsers(); }
  catch(e){ toast(e.message,true); }
  DELETE_TARGET=null;
}

/* ================= ADMIN: BORÇ / ÖDEME GİRİŞİ ================= */
async function loadTxUsers(){
  const users=await api('/api/users');
  window._txUsersAll=users.filter(u=>!u.isAdmin);
  renderTxUserOptions();
}
function renderTxUserOptions(){
  const q=normTr($('txUserFilter').value.trim());
  const users=(window._txUsersAll||[]).filter(u=>!q || normTr(u.kod).includes(q) || normTr(u.name).includes(q));
  $('txUserList').innerHTML=users.map(u=>`
    <div class="ap-memberitem${u.id==CURRENT_TX_USER?' active':''}" data-id="${u.id}">
      <div><span class="ap-memberitem-name">${esc(u.name)}</span><br><span class="ap-memberitem-code">${esc(u.kod)||'—'}</span></div>
      <span class="ap-memberitem-bal" style="color:${u.balance>0.005?'#f0655a':(u.balance<-0.005?'#5aa84a':'var(--ap-muted)')}">${fmt(u.balance)}</span>
    </div>`).join('') || `<div class="muted" style="text-align:center;padding:1.2rem;font-size:13px">${q?'Eşleşen üye yok.':'Üye yok.'}</div>`;
  if(CURRENT_TX_USER && !users.some(u=>u.id==CURRENT_TX_USER)){ CURRENT_TX_USER=null; $('txForm').classList.add('hide'); }
}
async function selectTxUser(id){
  CURRENT_TX_USER=id;
  document.querySelectorAll('#txUserList .ap-memberitem').forEach(el=>el.classList.toggle('active', el.dataset.id==id));
  const u=(window._txUsersAll||[]).find(x=>x.id==id);
  $('txSelName').textContent=u?u.name:'—';
  $('txSelCode').textContent=u?(u.kod||''):'';
  $('txForm').classList.remove('hide');
  $('txDate').value=new Date().toISOString().slice(0,10);
  setTxKind('borc');
  await refreshTxPanel();
}
function setTxKind(kind){
  $('txKind').value=kind;
  $('txKindBorc').classList.toggle('active', kind==='borc');
  $('txKindOdeme').classList.toggle('active', kind==='odeme');
  renderTxTypeOptions();
}
async function refreshTxPanel(){
  if(!CURRENT_TX_USER) return;
  const [txs,ledger]=await Promise.all([
    api('/api/users/'+CURRENT_TX_USER+'/transactions'),
    api('/api/users/'+CURRENT_TX_USER+'/ledger')
  ]);
  apStatCards($('txStats'), [
    {label:'Toplam Borç', value:fmt(ledger.totals.borc), color:'#f0655a'},
    {label:'Toplam Ödeme', value:fmt(ledger.totals.odeme), color:'#5aa84a'},
    {label:'Toplam Faiz', value:fmt(ledger.totals.faiz), color:'#e39238'},
    {label:'Bakiye', value:fmt(ledger.totals.bakiye), color:ledger.totals.bakiye>0.005?'#f0655a':'#5aa84a'}
  ]);
  const tb=$('txTable');
  if(txs.length===0){ tb.innerHTML=`<tr><td colspan="6" class="muted" style="text-align:center;padding:1.2rem">Henüz işlem yok.</td></tr>`; return; }
  tb.innerHTML=txs.map(t=>`
    <tr>
      <td class="ap-mono" style="color:var(--ap-muted)">${trDate(t.date)}</td>
      <td><span class="ap-tag ${t.kind}">${t.kind==='borc'?'Borç':'Ödeme'}</span></td>
      <td style="color:#c3cad6">${esc(t.type)||'—'}</td>
      <td>${esc(t.description)||'—'}</td>
      <td class="num ap-mono" style="font-weight:600;color:${t.kind==='borc'?'#f0655a':'#5aa84a'}">${fmt(t.amount)}</td>
      <td class="num" style="white-space:nowrap">
        ${t.kind==='odeme'?`<button class="ap-act-view" data-act="rcpttx" data-id="${t.id}">Makbuz</button> `:''}
        <button class="ap-act-del" data-act="deltx" data-id="${t.id}">Sil</button>
      </td>
    </tr>`).join('');
}
async function addTx(){
  if(!CURRENT_TX_USER){ toast('Önce üye seçin.',true); return; }
  const body={
    userId:Number(CURRENT_TX_USER), kind:$('txKind').value, date:$('txDate').value,
    amount:parseFloat($('txAmount').value), type:$('txType').value.trim(), description:$('txDesc').value.trim()
  };
  if(!body.date||!(body.amount>0)){ toast('Geçerli tarih ve tutar giriniz.',true); return; }
  try{
    await api('/api/transactions',{method:'POST',body});
    $('txAmount').value=''; $('txType').value=''; $('txDesc').value='';
    toast(body.kind==='borc'?'Borç eklendi.':'Ödeme eklendi.');
    refreshTxPanel(); loadUsers(); renderTxUserOptions();
  }catch(e){ toast(e.message,true); }
}
async function delTx(id){
  if(!confirm('Bu işlemi silmek istiyor musunuz?')) return;
  try{ await api('/api/transactions/'+id,{method:'DELETE'}); refreshTxPanel(); loadUsers(); renderTxUserOptions(); }
  catch(e){ toast(e.message,true); }
}
function openTxForUser(id){
  switchTab('giris');
  loadTxUsers().then(()=>selectTxUser(Number(id)));
}

/* ================= ADMIN: TOPLU BORÇLANDIRMA ================= */
function onBulkCheckToggle(){
  if($('btScheduleCheck').checked) return; // zamanlama modunda onay kutusu devre dışı, buton her zaman kendi mantığıyla açık
  $('bulkBtn').disabled=!$('btConfirmCheck').checked;
  $('bulkBtn').classList.toggle('ready', $('btConfirmCheck').checked);
}
function onBulkScheduleToggle(){
  const scheduling=$('btScheduleCheck').checked;
  $('btConfirmWrap').classList.toggle('hide', scheduling);
  $('bulkBtn').textContent=scheduling?'İleri Tarihli Kaydı Ekle':'Tüm Üyelere Borç İşle';
  if(scheduling){
    $('bulkBtn').disabled=false;
    $('bulkBtn').classList.add('ready');
  }else{
    onBulkCheckToggle();
  }
}
function openBulkModal(){
  if($('btScheduleCheck').checked){ scheduleBulkDebt(); return; }
  if(!$('btConfirmCheck').checked) return;
  const body={date:$('btDate').value, amount:parseFloat($('btAmount').value)};
  if(!body.date||!(body.amount>0)){ toast('Geçerli tarih ve tutar giriniz.',true); return; }
  const count=(window._txUsersAll||[]).length || (window._users||[]).filter(u=>!u.isAdmin).length;
  $('bulkModalCount').textContent=count;
  $('bulkModal').classList.remove('hide');
}
async function confirmBulkDebt(){
  $('bulkModal').classList.add('hide');
  const body={date:$('btDate').value, amount:parseFloat($('btAmount').value), type:$('btType').value.trim(), description:$('btDesc').value.trim()};
  try{
    const r=await api('/api/bulk-debt',{method:'POST',body});
    $('btResult').textContent=`✅ ${r.count} üyeye toplam ${fmt(body.amount*r.count)} borç yansıtıldı.`;
    $('btAmount').value=''; $('btDesc').value=''; renderBulkTypeOptions();
    $('btConfirmCheck').checked=false; onBulkCheckToggle();
    loadUsers();
    toast('Toplu borçlandırma tamamlandı.');
  }catch(e){ toast(e.message,true); }
}
async function scheduleBulkDebt(){
  const body={date:$('btDate').value, amount:parseFloat($('btAmount').value), type:$('btType').value.trim(), description:$('btDesc').value.trim()};
  if(!body.date||!(body.amount>0)){ toast('Geçerli tarih ve tutar giriniz.',true); return; }
  try{
    await api('/api/scheduled-bulk-debts',{method:'POST',body});
    $('btResult').textContent=`🕒 Kayıt eklendi — ${trDate(body.date)} tarihinde tüm üyelere otomatik işlenecek.`;
    $('btAmount').value=''; $('btDesc').value=''; $('btDate').value=''; renderBulkTypeOptions();
    toast('Kayıt zamanlandı.');
    loadScheduledBulkDebts();
  }catch(e){ toast(e.message,true); }
}
async function loadScheduledBulkDebts(){
  try{
    const list=await api('/api/scheduled-bulk-debts');
    window._scheduledBulkDebts=list;
    $('btScheduleCard').hidden=list.length===0;
    $('btScheduleTable').innerHTML=list.map(x=>`
      <tr>
        <td>${trDate(x.date)}</td>
        <td class="num">${fmt(x.amount)}</td>
        <td>${esc(x.type)||'—'}</td>
        <td>${esc(x.description)||'—'}</td>
        <td class="num"><button class="ap-act-del" data-id="${x.id}">Sil</button></td>
      </tr>`).join('');
  }catch(e){ /* sessizce geç, ana ekranı bloklamasın */ }
}
async function deleteScheduledBulkDebt(id){
  if(!confirm('Bu zamanlanmış kayıt iptal edilsin mi?')) return;
  try{ await api('/api/scheduled-bulk-debts/'+id,{method:'DELETE'}); loadScheduledBulkDebts(); toast('Zamanlanmış kayıt iptal edildi.'); }
  catch(e){ toast(e.message,true); }
}

/* ================= ADMIN: TOPLU ÖDEME GİRİŞİ (EXCEL YÜKLEME) ================= */
async function uploadBulkPayments(){
  const input=$('bulkPayFile');
  const file=input.files[0];
  if(!file){ toast('Önce bir Excel dosyası seçin.',true); return; }
  const btn=$('bulkPayUploadBtn'); btn.disabled=true; btn.textContent='Yükleniyor...';
  try{
    const fd=new FormData();
    fd.append('file', file);
    const r=await apiUpload('/api/bulk-payment-upload', fd);
    renderBulkPayResult(r);
    loadUsers();
    input.value='';
    toast(`Yükleme tamamlandı: ${r.success} başarılı, ${r.failed} hatalı.`, r.failed>0);
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.textContent='Yükle ve İşle'; }
}
function renderBulkPayResult(r){
  $('bulkPayLogCard').hidden=false;
  const ok=r.failed===0;
  $('bulkPaySummary').innerHTML=`
    <div style="display:flex;gap:1.4rem;flex-wrap:wrap">
      <div>Toplam satır: <b>${r.total}</b></div>
      <div style="color:#5aa84a">Başarılı: <b>${r.success}</b></div>
      <div style="color:${ok?'var(--ap-muted)':'#f0655a'}">Hatalı: <b>${r.failed}</b></div>
    </div>`;
  const wrap=$('bulkPayErrWrap');
  if(!r.errors || r.errors.length===0){ wrap.hidden=true; $('bulkPayErrTable').innerHTML=''; return; }
  wrap.hidden=false;
  $('bulkPayErrTable').innerHTML=r.errors.map(e=>`
    <tr>
      <td class="ap-mono">${e.row}</td>
      <td class="ap-mono">${esc(e.kod)||'—'}</td>
      <td style="color:#f0655a">${esc(e.reason)}</td>
    </tr>`).join('');
}

/* ================= ADMIN: BANKA ÖDEME YÜKLE ================= */
let bankRows=[];

async function parseBankFile(){
  const input=$('bankFile');
  const file=input.files[0];
  if(!file){ toast('Önce bir Excel dosyası seçin.',true); return; }
  const btn=$('bankParseBtn'); btn.disabled=true; btn.textContent='İşleniyor...';
  try{
    const fd=new FormData();
    fd.append('file', file);
    const rows=await apiUpload('/api/bank-upload/preview', fd);
    bankRows=rows.map(r=>({...r, status:'pending', resultReason:''}));
    $('bankLogCard').hidden=true;
    $('bankLogTable').innerHTML='';
    $('bankGridCard').hidden=bankRows.length===0;
    const withKod=bankRows.filter(r=>r.kod).length;
    $('bankGridSub').textContent=`${bankRows.length} satır okundu, ${withKod} satırda üye kodu tespit edildi. Aktarmadan önce kontrol edin, gerekirse hücreleri düzenleyin.`;
    renderBankGrid();
    if(bankRows.length===0) toast('Excel dosyasında işlenecek satır bulunamadı.', true);
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.textContent='Yükle ve Eşleştir'; }
}

function renderBankGrid(){
  $('bankGridBody').innerHTML=bankRows.map(r=>{
    const locked=r.status==='ok';
    const rowCls=r.status==='ok'?'bank-row-ok':r.status==='fail'?'bank-row-fail':'';
    const durum=r.status==='ok'
      ? `<span class="bank-status bank-status-ok">✓ Aktarıldı</span>`
      : r.status==='fail'
        ? `<span class="bank-status bank-status-fail">${esc(r.resultReason||'Hata')}</span>`
        : `<span class="bank-status bank-status-info">${esc(r.reason||'')}</span>`;
    return `<tr class="${rowCls}" data-row="${r.rowNum}">
      <td class="ap-mono">${r.rowNum}</td>
      <td><input data-field="date" value="${esc(r.date||'')}" ${locked?'disabled':''}></td>
      <td><input data-field="description" value="${esc(r.description||'')}" ${locked?'disabled':''}></td>
      <td class="num"><input data-field="amount" type="number" step="0.01" value="${r.amount??''}" ${locked?'disabled':''} style="text-align:right"></td>
      <td><input data-field="kod" value="${esc(r.kod||'')}" ${locked?'disabled':''} style="text-transform:uppercase"></td>
      <td>${durum}</td>
    </tr>`;
  }).join('');
  $('bankGridBody').querySelectorAll('tr').forEach(tr=>{
    const rn=Number(tr.dataset.row);
    tr.querySelectorAll('input').forEach(inp=>{
      inp.oninput=()=>{
        const row=bankRows.find(x=>x.rowNum===rn);
        if(!row) return;
        const f=inp.dataset.field;
        row[f]=(f==='amount')?(inp.value===''?null:Number(inp.value)):inp.value;
      };
    });
  });
  const pendingCount=bankRows.filter(r=>r.status!=='ok').length;
  $('bankImportHint').textContent = pendingCount<bankRows.length
    ? `${pendingCount} satır bekliyor (aktarılanlar hariç, sadece bunlar için tekrar denenecek).`
    : '';
}

async function doBankImport(){
  const pending=bankRows.filter(r=>r.status!=='ok');
  if(pending.length===0){ toast('Aktarılacak satır yok.'); return; }
  const btn=$('bankImportBtn'); btn.disabled=true; btn.textContent='Aktarılıyor...';
  try{
    const payload=pending.map(r=>({rowNum:r.rowNum, dateRaw:r.date, description:r.description, amount:r.amount, kod:r.kod, type:r.type}));
    const res=await api('/api/bank-upload/import', {method:'POST', body:{rows:payload}});
    const byRow={}; res.results.forEach(x=>byRow[x.rowNum]=x);
    bankRows.forEach(r=>{
      const x=byRow[r.rowNum];
      if(!x) return;
      r.status=x.ok?'ok':'fail';
      r.resultReason=x.ok?'':x.reason;
    });
    renderBankGrid();
    renderBankLog();
    const okN=res.results.filter(x=>x.ok).length, failN=res.results.length-okN;
    toast(`Aktarım tamamlandı: ${okN} başarılı, ${failN} hatalı.`, failN>0);
    if(okN>0) loadUsers();
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.textContent='Aktar'; }
}

function renderBankLog(){
  const attempted=bankRows.filter(r=>r.status==='ok'||r.status==='fail');
  if(attempted.length===0){ $('bankLogCard').hidden=true; return; }
  $('bankLogCard').hidden=false;
  const okN=attempted.filter(r=>r.status==='ok').length, failN=attempted.length-okN;
  $('bankLogSummary').innerHTML=`
    <div style="display:flex;gap:1.4rem;flex-wrap:wrap">
      <div>Denenen: <b>${attempted.length}</b></div>
      <div style="color:#5aa84a">Başarılı: <b>${okN}</b></div>
      <div style="color:${failN>0?'#f0655a':'var(--ap-muted)'}">Hatalı: <b>${failN}</b></div>
    </div>`;
  $('bankLogTable').innerHTML=attempted.map(r=>`
    <tr>
      <td class="ap-mono">${r.rowNum}</td>
      <td class="ap-mono">${esc(r.kod)||'—'}</td>
      <td style="color:${r.status==='ok'?'#5aa84a':'#f0655a'}">${r.status==='ok'?'Aktarıldı.':esc(r.resultReason)}</td>
    </tr>`).join('');
}

/* ================= ADMIN: PARAMETRELER (FAİZ ORANI LİSTESİ) ================= */
async function loadParamList(){
  const items=await api('/api/params');
  window._paramList=items;
  $('paramList').innerHTML=items.map(p=>`
    <tr>
      <td class="ap-mono">${trDate(p.startDate)}</td>
      <td class="ap-mono" style="color:var(--ap-muted)">${trDate(p.endDate)}</td>
      <td class="num ap-mono" style="font-weight:600;color:#e39238">%${Number(p.rate).toLocaleString('tr-TR',{minimumFractionDigits:2,maximumFractionDigits:2})}</td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-edit" data-act="editparam" data-id="${p.id}">Düzenle</button>
          <button class="ap-act-del" data-act="delparam" data-id="${p.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="4" class="muted" style="text-align:center;padding:1.2rem">Henüz faiz oranı tanımlanmadı.</td></tr>`;
}
async function saveParamItem(){
  const id=$('paramEditId').value;
  const err=$('paramErr'); err.classList.add('hide');
  const body={ startDate:$('paramStart').value, endDate:$('paramEnd').value, rate:parseFloat($('paramRate').value) };
  if(!body.startDate||!body.endDate){ err.textContent='Başlangıç ve bitiş tarihi zorunludur.'; err.classList.remove('hide'); return; }
  if(body.startDate>body.endDate){ err.textContent='Başlangıç tarihi, bitiş tarihinden sonra olamaz.'; err.classList.remove('hide'); return; }
  if(isNaN(body.rate)||body.rate<0){ err.textContent='Geçerli bir oran giriniz.'; err.classList.remove('hide'); return; }
  try{
    if(id) await api('/api/params/'+id,{method:'PUT',body});
    else   await api('/api/params',{method:'POST',body});
    toast(id?'Faiz oranı güncellendi.':'Faiz oranı eklendi.');
    resetParamForm(); loadParamList();
  }catch(e){ err.textContent=e.message; err.classList.remove('hide'); }
}
function editParamItem(id){
  const p=(window._paramList||[]).find(x=>x.id==id); if(!p) return;
  $('paramEditId').value=p.id;
  $('paramStart').value=p.startDate; $('paramEnd').value=p.endDate; $('paramRate').value=p.rate;
  $('paramSaveBtn').textContent='Güncelle';
  $('paramCancelBtn').classList.remove('hide');
  $('paramErr').classList.add('hide');
}
function resetParamForm(){
  $('paramEditId').value=''; $('paramStart').value=''; $('paramEnd').value=''; $('paramRate').value='';
  $('paramSaveBtn').textContent='Ekle';
  $('paramCancelBtn').classList.add('hide');
  $('paramErr').classList.add('hide');
}
async function delParamItem(id){
  if(!confirm('Bu faiz oranı tanımını silmek istiyor musunuz?')) return;
  try{ await api('/api/params/'+id,{method:'DELETE'}); toast('Faiz oranı silindi.'); loadParamList(); }
  catch(e){ toast(e.message,true); }
}

/* ================= ADMIN: HAREKET TİPLERİ ================= */
async function loadTxTypes(){
  const items=await api('/api/tx-types');
  window._txTypes=items;
  $('txTypeList').innerHTML=items.map(t=>`
    <tr>
      <td>${esc(t.name)}</td>
      <td><span class="ap-tag ${t.kind}">${t.kind==='borc'?'Borç':'Ödeme'}</span></td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-edit" data-act="edittxtype" data-id="${t.id}">Düzenle</button>
          <button class="ap-act-del" data-act="deltxtype" data-id="${t.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="3" class="muted" style="text-align:center;padding:1.2rem">Henüz hareket tipi tanımlanmadı.</td></tr>`;
  renderTxTypeOptions();
  renderBulkTypeOptions();
}
async function saveTxType(){
  const id=$('txTypeEditId').value;
  const err=$('txTypeErr'); err.classList.add('hide');
  const body={ name:$('txTypeName').value.trim(), kind:$('txTypeKind').value };
  if(!body.name){ err.textContent='Hareket tipi adı zorunludur.'; err.classList.remove('hide'); return; }
  try{
    if(id) await api('/api/tx-types/'+id,{method:'PUT',body});
    else   await api('/api/tx-types',{method:'POST',body});
    toast(id?'Hareket tipi güncellendi.':'Hareket tipi eklendi.');
    resetTxTypeForm(); loadTxTypes();
  }catch(e){ err.textContent=e.message; err.classList.remove('hide'); }
}
function editTxType(id){
  const t=(window._txTypes||[]).find(x=>x.id==id); if(!t) return;
  $('txTypeEditId').value=t.id;
  $('txTypeName').value=t.name; $('txTypeKind').value=t.kind;
  $('txTypeSaveBtn').textContent='Güncelle';
  $('txTypeCancelBtn').classList.remove('hide');
  $('txTypeErr').classList.add('hide');
}
function resetTxTypeForm(){
  $('txTypeEditId').value=''; $('txTypeName').value=''; $('txTypeKind').value='borc';
  $('txTypeSaveBtn').textContent='Ekle';
  $('txTypeCancelBtn').classList.add('hide');
  $('txTypeErr').classList.add('hide');
}
async function delTxType(id){
  if(!confirm('Bu hareket tipini silmek istiyor musunuz?')) return;
  try{ await api('/api/tx-types/'+id,{method:'DELETE'}); toast('Hareket tipi silindi.'); loadTxTypes(); }
  catch(e){ toast(e.message,true); }
}
function renderTxTypeOptions(){
  const kind=$('txKind').value||'borc';
  const items=(window._txTypes||[]).filter(t=>t.kind===kind);
  const prev=$('txType').value;
  $('txType').innerHTML=items.map(t=>`<option value="${esc(t.name)}">${esc(t.name)}</option>`).join('')
    || '<option value="">— tip tanımlı değil —</option>';
  if(items.some(t=>t.name===prev)) $('txType').value=prev;
  else if(items.length) $('txType').value=items[0].name;
}
/* Toplu Borçlandırma tip seçimi: yalnızca 'borç' türü hareket tipleri, varsayılan 'AİDAT' */
function renderBulkTypeOptions(){
  const items=(window._txTypes||[]).filter(t=>t.kind==='borc');
  const prev=$('btType').value;
  $('btType').innerHTML=items.map(t=>`<option value="${esc(t.name)}">${esc(t.name)}</option>`).join('')
    || '<option value="">— tip tanımlı değil —</option>';
  if(items.some(t=>t.name===prev)) $('btType').value=prev;
  else if(items.some(t=>t.name.toLocaleUpperCase('tr-TR')==='AİDAT')) $('btType').value=items.find(t=>t.name.toLocaleUpperCase('tr-TR')==='AİDAT').name;
  else if(items.length) $('btType').value=items[0].name;
}

/* ================= ADMIN: YAPAY ZEKA AYARLARI ================= */
async function loadAiSettings(){
  const s=await api('/api/ai-settings');
  $('aiApiKey').value=s.apiKey||''; $('aiModel').value=s.model||'claude-sonnet-5';
}
async function saveAiSettings(){
  const msg=$('aiSettingsMsg');
  const body={ apiKey:$('aiApiKey').value.trim(), model:$('aiModel').value.trim() };
  try{
    await api('/api/ai-settings',{method:'PUT',body});
    msg.textContent='Kaydedildi.'; toast('Yapay zeka ayarları güncellendi.');
  }catch(e){ msg.textContent=''; toast(e.message,true); }
}

/* ================= ADMIN: YAPAY ZEKA MUHASEBE ASİSTANI ================= */
window._aiHistory=[];
async function askAi(question){
  question=(question||'').trim();
  if(!question) return;
  $('aiQuestion').value='';
  const idx=window._aiHistory.length;
  window._aiHistory.push({question, answer:'', tableTitle:null, columns:null, rows:null});
  const box=$('aiConversation');
  const block=document.createElement('div');
  block.className='ai-qa'; block.dataset.idx=idx;
  block.innerHTML=`<div class="ai-q">Soru: <b>${esc(question)}</b></div><div class="ai-a ai-loading">Düşünüyor...</div>`;
  box.prepend(block);

  try{
    const r=await api('/api/ai/ask',{method:'POST',body:{question}});
    window._aiHistory[idx]={question, answer:r.answer||'', tableTitle:r.tableTitle||null, columns:r.columns||null, rows:r.rows||null};
    renderAiBlock(block, idx);
  }catch(e){
    block.querySelector('.ai-a').className='ai-a ai-error';
    block.querySelector('.ai-a').textContent=e.message;
  }
}
function renderAiBlock(block, idx){
  const item=window._aiHistory[idx];
  const aEl=block.querySelector('.ai-a');
  aEl.className='ai-a'; aEl.textContent=item.answer;

  const hasTable=item.columns && item.columns.length && item.rows;
  if(!hasTable) return;

  const wrap=document.createElement('div');
  wrap.className='ai-table-wrap';
  const titleHtml=item.tableTitle?`<div class="ai-table-title">${esc(item.tableTitle)}</div>`:'';
  const theadHtml='<thead><tr>'+item.columns.map(c=>`<th>${esc(c)}</th>`).join('')+'</tr></thead>';
  const tbodyHtml='<tbody>'+item.rows.map(row=>'<tr>'+item.columns.map(c=>{
    const v=row[c];
    const isNum=typeof v==='number';
    return `<td class="${isNum?'num ap-mono':''}">${isNum?fmt(v):esc(v??'—')}</td>`;
  }).join('')+'</tr>').join('')+'</tbody>';

  wrap.innerHTML=`${titleHtml}
    <div class="ai-table-scroll"><table class="ap-table">${theadHtml}${tbodyHtml}</table></div>
    <div class="ai-actions">
      <button class="ap-btn-ghost-sm" data-act="ai-excel">⭳ Excel İndir</button>
      <button class="ap-btn-ghost-sm" data-act="ai-pdf">⭳ PDF İndir</button>
      <input type="email" class="ai-email-input" placeholder="e-posta adresi">
      <button class="ap-btn-ghost-sm" data-act="ai-email">✉ Gönder</button>
      <span class="ai-msg"></span>
    </div>`;
  block.appendChild(wrap);
}
async function aiExportExcel(idx){
  const item=window._aiHistory[idx];
  const body={ title:item.tableTitle||'Rapor', answer:item.answer, columns:item.columns, rows:item.rows };
  const res=await fetch('/api/ai/export-excel',{method:'POST',headers:{'Content-Type':'application/json','Authorization':'Bearer '+TOKEN},body:JSON.stringify(body)});
  if(!res.ok){ toast('Excel oluşturulamadı.',true); return; }
  const blob=await res.blob();
  const a=document.createElement('a'); a.href=URL.createObjectURL(blob); a.download='yz-rapor.xlsx';
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(()=>URL.revokeObjectURL(a.href),1000);
}
async function aiExportPdf(idx){
  const item=window._aiHistory[idx];
  const body={ title:item.tableTitle||'Rapor', answer:item.answer, columns:item.columns, rows:item.rows };
  const res=await fetch('/api/ai/export-pdf',{method:'POST',headers:{'Content-Type':'application/json','Authorization':'Bearer '+TOKEN},body:JSON.stringify(body)});
  if(!res.ok){ toast('PDF oluşturulamadı.',true); return; }
  const blob=await res.blob();
  const a=document.createElement('a'); a.href=URL.createObjectURL(blob); a.download='yz-rapor.pdf';
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(()=>URL.revokeObjectURL(a.href),1000);
}
async function aiEmailReport(idx, toEmail, msgEl, format){
  const item=window._aiHistory[idx];
  if(!toEmail){ msgEl.textContent='E-posta adresi girin.'; msgEl.className='ai-msg bad'; return; }
  msgEl.textContent='Gönderiliyor...'; msgEl.className='ai-msg';
  try{
    await api('/api/ai/email',{method:'POST',body:{ to:toEmail, format, title:item.tableTitle||'Rapor', answer:item.answer, columns:item.columns, rows:item.rows }});
    msgEl.textContent='Gönderildi.'; msgEl.className='ai-msg ok';
  }catch(e){ msgEl.textContent=e.message; msgEl.className='ai-msg bad'; }
}

/* ================= ADMIN: SMTP / MAIL AYARLARI ================= */
async function loadMailSettings(){
  const s=await api('/api/mail-settings');
  $('smtpHost').value=s.smtpHost||''; $('smtpPort').value=s.smtpPort||587;
  $('smtpUser').value=s.smtpUser||''; $('smtpPassword').value=s.smtpPassword||'';
  $('smtpFrom').value=s.smtpFrom||''; $('smtpFromName').value=s.smtpFromName||'';
  $('smtpTls').checked=!!s.smtpUseStartTls;
  $('reminderSubject').value=s.reminderSubject||''; $('reminderBody').value=s.reminderBody||'';
}
async function saveMailSettings(){
  const msg=$('mailSettingsMsg');
  const body={
    smtpHost:$('smtpHost').value.trim(), smtpPort:parseInt($('smtpPort').value)||587,
    smtpUser:$('smtpUser').value.trim(), smtpPassword:$('smtpPassword').value,
    smtpFrom:$('smtpFrom').value.trim(), smtpFromName:$('smtpFromName').value.trim(),
    smtpUseStartTls:$('smtpTls').checked,
    reminderSubject:$('reminderSubject').value.trim(), reminderBody:$('reminderBody').value
  };
  try{
    await api('/api/mail-settings',{method:'PUT',body});
    msg.textContent='Kaydedildi.'; toast('SMTP ve şablon ayarları güncellendi.');
  }catch(e){ msg.textContent=''; toast(e.message,true); }
}

/* ================= ADMIN: ÜYE BİLGİ DEĞİŞİKLİKLERİ ================= */
async function loadContactChanges(){
  const items=await api('/api/contact-changes');
  const rows=[];
  items.forEach(c=>{
    const fields=[['E-posta',c.oldEmail,c.newEmail],['Telefon',c.oldPhone,c.newPhone],['Adres',c.oldAddress,c.newAddress]];
    fields.forEach(([field,oldV,newV])=>{
      if((oldV||'')===(newV||'')) return;
      rows.push({date:c.changedAt, kod:c.kod, name:c.name, field, oldV:oldV||'—', newV:newV||'—'});
    });
  });
  $('changeTable').innerHTML=rows.map(r=>`
    <tr>
      <td class="ap-mono" style="color:var(--ap-muted);white-space:nowrap">${trDate(r.date.slice(0,10))}</td>
      <td class="ap-mono">${esc(r.kod)||'—'}</td>
      <td style="font-weight:500">${esc(r.name)}</td>
      <td><span class="ap-role-member">${r.field}</span></td>
      <td>
        <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap">
          <span class="ap-mono" style="text-decoration:line-through;color:#6c7688;font-size:12.5px">${esc(r.oldV)}</span>
          <span style="color:#4f7cf0">→</span>
          <span class="ap-mono" style="color:#5aa84a;font-size:12.5px;font-weight:500">${esc(r.newV)}</span>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="5" class="muted" style="text-align:center;padding:1.2rem">Henüz bir değişiklik yok.</td></tr>`;
}

/* ================= ADMIN: HATIRLATMA ================= */
async function sendReminders(){
  if(!confirm('Bakiyesi olan ve e-postası kayıtlı tüm üyelere hatırlatma gönderilecek. Devam edilsin mi?')) return;
  const btn=$('sendRemindersBtn'); btn.disabled=true; btn.textContent='Gönderiliyor...';
  try{
    const r=await api('/api/reminders/send',{method:'POST'});
    if(r.errors&&r.errors.length) toast(`${r.sent} gönderildi. Uyarı: ${r.errors[0]}`,true);
    else toast(`✉ ${r.sent} hatırlatma gönderildi, ${r.skipped} üye atlandı.`);
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.textContent='✉ Hatırlatma Gönder'; }
}

/* ================= ADMIN: E-POSTA BİLDİRİM ================= */

/* ---- Subtab 1: Toplu Mail Gönderimi ---- */
async function loadMembersWithEmail(){
  window._mailMembers = await api('/api/members-with-email');
  renderMailMemberList();
}
function renderMailMemberList(){
  const q = normTr($('bulkMailSearch').value.trim());
  const members = (window._mailMembers||[]).filter(m => !q || normTr(m.name).includes(q) || normTr(m.kod).includes(q));
  const checked = window._mailChecked || new Set((window._mailMembers||[]).map(m=>m.id));
  window._mailChecked = checked;
  $('bulkMailList').innerHTML = members.map(m=>`
    <label class="ap-check-row">
      <input type="checkbox" data-id="${m.id}" ${checked.has(m.id)?'checked':''}>
      <div>
        <div class="ap-check-row-name">${esc(m.name)}</div>
        <div class="ap-check-row-meta">${esc(m.kod)||'—'} · ${esc(m.email)}</div>
      </div>
    </label>`).join('') || `<div class="muted" style="padding:1rem;text-align:center">E-postası tanımlı üye bulunamadı.</div>`;
  updateMailCount();
}
function updateMailCount(){
  $('bulkMailCount').textContent = (window._mailChecked?window._mailChecked.size:0) + ' üye seçili';
}
async function loadMailTemplates(){
  const list = await api('/api/mail-templates');
  window._mailTemplates = list;
  $('bulkMailTemplate').innerHTML = '<option value="">— şablon seçin —</option>' +
    list.map(t=>`<option value="${t.id}">${esc(t.name)}</option>`).join('');
  renderTplList();
}
async function sendBulkMail(){
  const templateId = $('bulkMailTemplate').value;
  const tpl = (window._mailTemplates||[]).find(t=>String(t.id)===String(templateId));
  if(!tpl){ toast('Önce bir mail şablonu seçin.',true); return; }
  const ids = Array.from(window._mailChecked||[]);
  if(ids.length===0){ toast('En az bir üye seçmelisiniz.',true); return; }
  if(!confirm(`${ids.length} üyeye "${tpl.name}" şablonuyla e-posta gönderilecek. Devam edilsin mi?`)) return;
  const btn=$('bulkMailSendBtn'); btn.disabled=true; btn.textContent='Gönderiliyor...';
  const msg=$('bulkMailMsg'); msg.textContent='';
  try{
    const r=await api('/api/mail/bulk-send',{method:'POST',body:{userIds:ids,templateId:Number(templateId)}});
    msg.textContent = `${r.sent} gönderildi, ${r.skipped} atlandı.` + (r.errors&&r.errors.length?` İlk hata: ${r.errors[0]}`:'');
    toast(`✉ ${r.sent} e-posta gönderildi.`);
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.textContent='Gönder'; }
}

/* ---- Subtab 2: Mail Şablonları ---- */
function renderTplList(){
  const list = window._mailTemplates||[];
  $('tplList').innerHTML = list.map(t=>`
    <div class="ap-tpl-item" data-id="${t.id}">
      <div>${esc(t.name)} ${t.attachStatement?'<span class="ap-role-member" style="font-size:10px">EKSTRE EKİ</span>':''}</div>
      <div class="ap-tpl-item-sub">${esc(t.subject)||'(konu boş)'}</div>
    </div>`).join('') || `<div class="muted" style="padding:.6rem 0">Henüz şablon yok.</div>`;
  document.querySelectorAll('#tplList .ap-tpl-item').forEach(el=>
    el.classList.toggle('active', String(el.dataset.id)===String($('tplEditId').value)));
}
function newTplForm(){
  $('tplEditId').value=''; $('tplName').value=''; $('tplSubject').value=''; $('tplBody').value=''; $('tplAttachStatement').checked=false;
  $('tplDeleteBtn').classList.add('hide'); $('tplMsg').textContent='';
  renderTplList();
}
function editTplForm(id){
  const t=(window._mailTemplates||[]).find(x=>String(x.id)===String(id)); if(!t) return;
  $('tplEditId').value=t.id; $('tplName').value=t.name; $('tplSubject').value=t.subject||''; $('tplBody').value=t.body||'';
  $('tplAttachStatement').checked=!!t.attachStatement;
  $('tplDeleteBtn').classList.remove('hide'); $('tplMsg').textContent='';
  renderTplList();
}
async function saveTpl(){
  const name=$('tplName').value.trim();
  if(!name){ toast('Şablon adı zorunludur.',true); return; }
  const body={name, subject:$('tplSubject').value, body:$('tplBody').value, attachStatement:$('tplAttachStatement').checked};
  const id=$('tplEditId').value;
  try{
    if(id) await api('/api/mail-templates/'+id,{method:'PUT',body});
    else await api('/api/mail-templates',{method:'POST',body});
    toast('Şablon kaydedildi.');
    await loadMailTemplates();
    if(!id) newTplForm();
  }catch(e){ toast(e.message,true); }
}
async function deleteTpl(){
  const id=$('tplEditId').value; if(!id) return;
  if(!confirm('Bu şablonu silmek istiyor musunuz?')) return;
  try{ await api('/api/mail-templates/'+id,{method:'DELETE'}); toast('Şablon silindi.'); await loadMailTemplates(); newTplForm(); }
  catch(e){ toast(e.message,true); }
}

/* ---- Subtab 3: Toplu Makbuz Gönderimi ---- */
async function loadReceiptSettings(){
  const s=await api('/api/receipt-settings');
  $('rcptSubject').value=s.mailSubject||''; $('rcptBody').value=s.mailBody||'';
}
async function saveReceiptSettings(){
  try{
    await api('/api/receipt-settings',{method:'PUT',body:{mailSubject:$('rcptSubject').value,mailBody:$('rcptBody').value}});
    toast('Makbuz e-posta şablonu kaydedildi.');
  }catch(e){ toast(e.message,true); }
}
async function listReceipts(){
  const from=$('rcptFrom').value, to=$('rcptTo').value;
  if(!from||!to){ toast('Başlangıç ve bitiş tarihi seçiniz.',true); return; }
  try{
    const list=await api('/api/receipts?from='+from+'&to='+to);
    window._receiptRows=list;
    renderReceiptTable();
  }catch(e){ toast(e.message,true); }
}
function renderReceiptTable(){
  const list=window._receiptRows||[];
  $('rcptCount').textContent = list.length?`(${list.length} ödeme)`:'';
  $('rcptTable').innerHTML = list.map(r=>`
    <tr>
      <td class="ap-mono" style="color:var(--ap-muted)">${trDate(r.date)}</td>
      <td>${esc(r.userName)} <span class="ap-mono" style="color:var(--ap-muted);font-size:11.5px">${esc(r.userKod)||''}</span></td>
      <td class="ap-mono">${esc(r.receiptNo)}</td>
      <td class="num ap-mono">${fmt(r.amount)}</td>
      <td><input class="ap-mono" style="width:100%" data-tx="${r.txId}" data-act="rcptemail" value="${esc(r.userEmail)}" placeholder="e-posta adresi"></td>
      <td class="num"><button class="ap-act-view" data-act="rcptview" data-id="${r.txId}">Makbuz</button></td>
    </tr>`).join('') || `<tr><td colspan="6" class="muted" style="text-align:center;padding:1.2rem">Seçilen aralıkta ödeme bulunamadı.</td></tr>`;
}
async function sendReceiptBulk(){
  const list=window._receiptRows||[];
  if(list.length===0){ toast('Önce bir tarih aralığı listeleyin.',true); return; }
  const items=[];
  document.querySelectorAll('#rcptTable input[data-act="rcptemail"]').forEach(inp=>{
    const email=inp.value.trim();
    if(email) items.push({txId:Number(inp.dataset.tx), email});
  });
  if(items.length===0){ toast('E-postası girilmiş satır yok.',true); return; }
  if(!confirm(`${items.length} makbuz e-posta ile gönderilecek. Devam edilsin mi?`)) return;
  const btn=$('rcptSendBtn'); btn.disabled=true; btn.textContent='Gönderiliyor...';
  const msg=$('rcptMsg'); msg.textContent='';
  try{
    const r=await api('/api/receipts/bulk-email',{method:'POST',body:{items,subject:$('rcptSubject').value,body:$('rcptBody').value}});
    msg.textContent = `${r.sent} gönderildi, ${r.skipped} atlandı.` + (r.errors&&r.errors.length?` İlk hata: ${r.errors[0]}`:'');
    toast(`✉ ${r.sent} makbuz gönderildi.`);
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.textContent='Tümünü Gönder'; }
}

/* ================= ADMIN: YEDEKLEME ================= */
function fmtBytes(n){
  n=Number(n)||0;
  if(n<1024) return n+' B';
  if(n<1024*1024) return (n/1024).toFixed(1)+' KB';
  return (n/1024/1024).toFixed(1)+' MB';
}
function fmtDateTime(iso){
  if(!iso) return '—';
  const d=new Date(iso);
  if(isNaN(d)) return iso;
  return String(d.getDate()).padStart(2,'0')+'.'+String(d.getMonth()+1).padStart(2,'0')+'.'+d.getFullYear()+' '+String(d.getHours()).padStart(2,'0')+':'+String(d.getMinutes()).padStart(2,'0');
}
async function loadBackupSettings(){
  const s=await api('/api/backup-settings');
  $('bkEnabled').checked=s.scheduleEnabled;
  $('bkFrequency').value=s.scheduleFrequency;
  $('bkDayOfWeek').value=s.scheduleDayOfWeek;
  $('bkHour').value=s.scheduleHour;
  $('bkMinute').value=s.scheduleMinute;
  $('bkDestLocal').checked=s.destinationLocal;
  $('bkDestDrive').checked=s.destinationDrive;
  toggleBkDayOfWeek();
  $('bkStatus').textContent = s.lastRunAt ? `Son çalışma: ${trDate(s.lastRunAt)} — ${s.lastRunStatus||''}` : 'Henüz otomatik yedekleme çalışmadı.';
}
function toggleBkDayOfWeek(){
  $('bkDayOfWeekWrap').classList.toggle('hide', $('bkFrequency').value!=='weekly');
}
async function saveBackupSettings(){
  const body={
    scheduleEnabled:$('bkEnabled').checked, scheduleFrequency:$('bkFrequency').value,
    scheduleDayOfWeek:Number($('bkDayOfWeek').value), scheduleHour:Number($('bkHour').value)||0,
    scheduleMinute:Number($('bkMinute').value)||0, destinationLocal:$('bkDestLocal').checked, destinationDrive:$('bkDestDrive').checked
  };
  try{ await api('/api/backup-settings',{method:'PUT',body}); toast('Yedekleme zamanlaması kaydedildi.'); }
  catch(e){ toast(e.message,true); }
}
async function backupNow(local, drive){
  const msg=$('backupNowMsg'); msg.textContent='Yedekleniyor...';
  try{
    const r=await api('/api/backup/create',{method:'POST',body:{local,drive}});
    msg.textContent = r.status || 'Tamamlandı.';
    toast('Yedekleme tamamlandı.');
    loadBackupList();
  }catch(e){ msg.textContent=''; toast(e.message,true); }
}
async function loadBackupList(){
  const r=await api('/api/backup/list');
  $('backupLocalTable').innerHTML=(r.local||[]).map(f=>`
    <tr>
      <td class="ap-mono">${esc(f.name)}</td>
      <td class="ap-mono">${fmtBytes(f.sizeBytes)}</td>
      <td class="ap-mono" style="color:var(--ap-muted)">${fmtDateTime(f.createdAt)}</td>
      <td class="num" style="white-space:nowrap">
        <button class="ap-act-entry" data-act="dlbackup" data-name="${esc(f.name)}">İndir</button>
        <button class="ap-act-del" data-act="restorelocal" data-name="${esc(f.name)}">Geri Yükle</button>
      </td>
    </tr>`).join('') || `<tr><td colspan="4" class="muted" style="text-align:center;padding:1rem">Henüz yerel yedek yok.</td></tr>`;

  const driveLabel=$('backupDriveLabel');
  if(!r.driveConnected){
    driveLabel.textContent='Google Drive Yedekleri (bağlı değil)';
    $('backupDriveTable').innerHTML=`<tr><td colspan="4" class="muted" style="text-align:center;padding:1rem">Google Drive bağlı değil. Parametreler → Google Drive Ayarları'ndan bağlanabilirsiniz.</td></tr>`;
  } else if(r.drive && r.drive.error){
    driveLabel.textContent='Google Drive Yedekleri';
    $('backupDriveTable').innerHTML=`<tr><td colspan="4" class="muted" style="text-align:center;padding:1rem">${esc(r.drive.error)}</td></tr>`;
  } else {
    driveLabel.textContent='Google Drive Yedekleri';
    $('backupDriveTable').innerHTML=(r.drive||[]).map(f=>`
      <tr>
        <td class="ap-mono">${esc(f.name)}</td>
        <td class="ap-mono">${fmtBytes(f.sizeBytes)}</td>
        <td class="ap-mono" style="color:var(--ap-muted)">${fmtDateTime(f.createdAt)}</td>
        <td class="num"><button class="ap-act-del" data-act="restoredrive" data-id="${f.id}" data-name="${esc(f.name)}">Geri Yükle</button></td>
      </tr>`).join('') || `<tr><td colspan="4" class="muted" style="text-align:center;padding:1rem">Henüz Drive yedeği yok.</td></tr>`;
  }
}
async function restoreLocal(fileName){
  if(!confirm(`"${fileName}" yedeğinden geri yüklenecek. Mevcut veriler önce otomatik olarak ayrıca yedeklenecek, ardından bu yedekle değiştirilecek. Devam edilsin mi?`)) return;
  const msg=$('restoreMsg'); msg.textContent='Geri yükleniyor...';
  try{
    const r=await api('/api/backup/restore-local',{method:'POST',body:{fileName}});
    msg.textContent=`Geri yükleme tamamlandı. Güvenlik yedeği: ${r.safetyBackup}`;
    toast('Geri yükleme tamamlandı.');
    loadBackupList(); loadDashboard(); loadTrendChart(); loadUsers();
  }catch(e){ msg.textContent=''; toast(e.message,true); }
}
async function restoreDrive(fileId, name){
  if(!confirm(`"${name}" (Drive) yedeğinden geri yüklenecek. Mevcut veriler önce otomatik olarak ayrıca yedeklenecek, ardından bu yedekle değiştirilecek. Devam edilsin mi?`)) return;
  const msg=$('restoreMsg'); msg.textContent='Drive\'dan indirilip geri yükleniyor...';
  try{
    const r=await api('/api/backup/restore-drive',{method:'POST',body:{fileId}});
    msg.textContent=`Geri yükleme tamamlandı. Güvenlik yedeği: ${r.safetyBackup}`;
    toast('Geri yükleme tamamlandı.');
    loadBackupList(); loadDashboard(); loadTrendChart(); loadUsers();
  }catch(e){ msg.textContent=''; toast(e.message,true); }
}
async function restoreUpload(file){
  if(!confirm(`"${file.name}" dosyasından geri yüklenecek. Mevcut veriler önce otomatik olarak ayrıca yedeklenecek, ardından bu dosyayla değiştirilecek. Devam edilsin mi?`)) return;
  const msg=$('restoreMsg'); msg.textContent='Yükleniyor ve geri yükleniyor...';
  try{
    const fd=new FormData(); fd.append('file', file);
    const r=await apiUpload('/api/backup/restore-upload', fd);
    msg.textContent=`Geri yükleme tamamlandı. Güvenlik yedeği: ${r.safetyBackup}`;
    toast('Geri yükleme tamamlandı.');
    loadBackupList(); loadDashboard(); loadTrendChart(); loadUsers();
  }catch(e){ msg.textContent=''; toast(e.message,true); }
}

/* ---- Google Drive ayarları (Parametreler) ---- */
async function loadGoogleDriveSettings(){
  $('gdRedirectUri').value = location.origin + '/api/google-drive/callback';
  const s=await api('/api/google-drive-settings');
  $('gdClientId').value=s.clientId||''; $('gdClientSecret').value=s.clientSecret||'';
  $('gdDisconnectBtn').classList.toggle('hide', !s.connected);
  $('gdStatus').textContent = s.connected ? `✅ Bağlı: ${s.connectedEmail}` : 'Henüz bağlı değil.';
}
async function saveGoogleDriveSettings(){
  try{
    await api('/api/google-drive-settings',{method:'PUT',body:{clientId:$('gdClientId').value.trim(), clientSecret:$('gdClientSecret').value.trim()}});
    toast('Google Drive ayarları kaydedildi.');
  }catch(e){ toast(e.message,true); }
}
async function connectGoogleDrive(){
  try{
    const r=await api('/api/google-drive/auth-url');
    window.open(r.url, '_blank');
    toast('Tarayıcıda açılan sayfada Google hesabınızla onay verin.');
  }catch(e){ toast(e.message,true); }
}
async function disconnectGoogleDrive(){
  if(!confirm('Google Drive bağlantısını kaldırmak istiyor musunuz?')) return;
  try{ await api('/api/google-drive/disconnect',{method:'POST'}); toast('Bağlantı kaldırıldı.'); loadGoogleDriveSettings(); }
  catch(e){ toast(e.message,true); }
}

/* ================= ADMIN: KOOPERATİF DAİRELERİ ================= */
async function loadUnits(){
  const list=await api('/api/units');
  window._units=list;
  renderUnitUserOptions();
  renderUnitList();
}
function renderUnitUserOptions(){
  const members=(window._users||[]).filter(u=>!u.isAdmin);
  const prev=$('unitUserId').value;
  $('unitUserId').innerHTML = '<option value="">KOOPERATİF</option>' +
    members.map(m=>`<option value="${m.id}">${esc(m.name)}${m.kod?' ('+esc(m.kod)+')':''}</option>`).join('');
  if(prev) $('unitUserId').value=prev;
}
function renderUnitList(){
  const q=normTr($('unitSearch').value.trim());
  const list=(window._units||[]).filter(u=>!q || normTr(u.blokDaire).includes(q) || normTr(u.memberName).includes(q));
  $('unitList').innerHTML=list.map(u=>`
    <tr>
      <td>${esc(u.blokDaire)}</td>
      <td>${esc(u.roomCount)}</td>
      <td class="num ap-mono">${u.m2!=null?u.m2:'—'}</td>
      <td class="num ap-mono">${u.price2022!=null?fmt(u.price2022):'—'}</td>
      <td>${u.userId?esc(u.memberName):'<span class="ap-role-admin">KOOPERATİF</span>'}</td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-edit" data-act="editunit" data-id="${u.id}">Düzenle</button>
          <button class="ap-act-del" data-act="delunit" data-id="${u.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="6" class="muted" style="text-align:center;padding:1.2rem">Henüz daire tanımlanmadı.</td></tr>`;
}
async function saveUnit(){
  const err=$('unitErr'); err.classList.add('hide');
  const body={
    blokDaire:$('unitBlokDaire').value.trim(), roomCount:$('unitRoomCount').value,
    m2:$('unitM2').value===''?null:parseFloat($('unitM2').value),
    price2022:$('unitPrice').value===''?null:parseFloat($('unitPrice').value),
    userId:$('unitUserId').value===''?null:Number($('unitUserId').value)
  };
  if(!body.blokDaire){ err.textContent='Blok/Daire bilgisi zorunludur.'; err.classList.remove('hide'); return; }
  const id=$('unitEditId').value;
  try{
    if(id) await api('/api/units/'+id,{method:'PUT',body});
    else await api('/api/units',{method:'POST',body});
    toast(id?'Daire güncellendi.':'Daire eklendi.');
    resetUnitForm(); loadUnits();
  }catch(e){ err.textContent=e.message; err.classList.remove('hide'); }
}
function editUnit(id){
  const u=(window._units||[]).find(x=>x.id==id); if(!u) return;
  $('unitEditId').value=u.id; $('unitBlokDaire').value=u.blokDaire; $('unitRoomCount').value=u.roomCount;
  $('unitM2').value=u.m2!=null?u.m2:''; $('unitPrice').value=u.price2022!=null?u.price2022:'';
  $('unitUserId').value=u.userId||'';
  $('unitSaveBtn').textContent='Güncelle';
  $('unitCancelBtn').classList.remove('hide');
  $('unitErr').classList.add('hide');
}
function resetUnitForm(){
  $('unitEditId').value=''; $('unitBlokDaire').value=''; $('unitRoomCount').value='1+1';
  $('unitM2').value=''; $('unitPrice').value=''; $('unitUserId').value='';
  $('unitSaveBtn').textContent='Ekle';
  $('unitCancelBtn').classList.add('hide');
  $('unitErr').classList.add('hide');
}
async function delUnit(id){
  if(!confirm('Bu daireyi silmek istiyor musunuz?')) return;
  try{ await api('/api/units/'+id,{method:'DELETE'}); toast('Daire silindi.'); loadUnits(); }
  catch(e){ toast(e.message,true); }
}

/* ================= ADMIN: GİDER TAKİBİ ================= */
async function loadExpenses(){
  window._expenses=await api('/api/expenses');
  renderExpenseList();
}
function renderExpenseList(){
  const q=normTr($('expSearch').value.trim());
  const list=(window._expenses||[]).filter(x=>!q || normTr(x.description).includes(q) || normTr(x.invoiceNo).includes(q));
  $('expList').innerHTML=list.map(x=>`
    <tr>
      <td class="ap-mono" style="color:var(--ap-muted)">${trDate(x.expenseDate)}</td>
      <td class="num ap-mono">${fmt(x.expenseAmount)}</td>
      <td class="ap-mono" style="color:var(--ap-muted)">${trDate(x.paymentDate)}</td>
      <td class="num ap-mono">${fmt(x.paymentAmount)}</td>
      <td class="ap-mono">${esc(x.invoiceNo)||'—'}</td>
      <td>${esc(x.description)||'—'}</td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-edit" data-act="editexp" data-id="${x.id}">Düzenle</button>
          <button class="ap-act-del" data-act="delexp" data-id="${x.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="7" class="muted" style="text-align:center;padding:1.2rem">Henüz gider kaydı yok.</td></tr>`;
}
async function saveExpense(){
  const err=$('expErr'); err.classList.add('hide');
  const body={
    expenseDate:$('expExpenseDate').value, expenseAmount:parseFloat($('expExpenseAmount').value)||0,
    paymentDate:$('expPaymentDate').value, paymentAmount:parseFloat($('expPaymentAmount').value)||0,
    invoiceNo:$('expInvoiceNo').value.trim(), description:$('expDescription').value.trim()
  };
  if(!body.expenseDate||!body.paymentDate){ err.textContent='Giderin tarihi ve ödeme tarihi zorunludur.'; err.classList.remove('hide'); return; }
  const id=$('expEditId').value;
  try{
    if(id) await api('/api/expenses/'+id,{method:'PUT',body});
    else await api('/api/expenses',{method:'POST',body});
    toast(id?'Gider güncellendi.':'Gider eklendi.');
    resetExpenseForm(); loadExpenses();
  }catch(e){ err.textContent=e.message; err.classList.remove('hide'); }
}
function editExpense(id){
  const x=(window._expenses||[]).find(e=>e.id==id); if(!x) return;
  $('expEditId').value=x.id; $('expExpenseDate').value=x.expenseDate; $('expExpenseAmount').value=x.expenseAmount;
  $('expPaymentDate').value=x.paymentDate; $('expPaymentAmount').value=x.paymentAmount;
  $('expInvoiceNo').value=x.invoiceNo||''; $('expDescription').value=x.description||'';
  $('expSaveBtn').textContent='Güncelle'; $('expCancelBtn').classList.remove('hide'); $('expErr').classList.add('hide');
}
function resetExpenseForm(){
  $('expEditId').value=''; $('expExpenseDate').value=''; $('expExpenseAmount').value='';
  $('expPaymentDate').value=''; $('expPaymentAmount').value=''; $('expInvoiceNo').value=''; $('expDescription').value='';
  $('expSaveBtn').textContent='Ekle'; $('expCancelBtn').classList.add('hide'); $('expErr').classList.add('hide');
}
async function delExpense(id){
  if(!confirm('Bu gider kaydını silmek istiyor musunuz?')) return;
  try{ await api('/api/expenses/'+id,{method:'DELETE'}); toast('Gider silindi.'); loadExpenses(); }
  catch(e){ toast(e.message,true); }
}

/* ================= ADMIN: KOOPERATİF BORÇLARI ================= */
async function loadCoopDebts(){
  window._debts=await api('/api/coop-debts');
  renderDebtList();
}
function renderDebtList(){
  const q=normTr($('debtSearch').value.trim());
  const list=(window._debts||[]).filter(x=>!q || normTr(x.creditor).includes(q));
  $('debtList').innerHTML=list.map(x=>`
    <tr>
      <td>${esc(x.creditor)}</td>
      <td>${esc(x.description)||'—'}</td>
      <td class="num ap-mono">${fmt(x.amount)}</td>
      <td class="ap-mono" style="color:var(--ap-muted)">${trDate(x.updatedAt.slice(0,10))}</td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-edit" data-act="editdebt" data-id="${x.id}">Düzenle</button>
          <button class="ap-act-del" data-act="deldebt" data-id="${x.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="5" class="muted" style="text-align:center;padding:1.2rem">Henüz borç kaydı yok.</td></tr>`;
}
async function saveDebt(){
  const err=$('debtErr'); err.classList.add('hide');
  const body={creditor:$('debtCreditor').value.trim(), description:$('debtDescription').value.trim(), amount:parseFloat($('debtAmount').value)||0};
  if(!body.creditor){ err.textContent='Alacaklı zorunludur.'; err.classList.remove('hide'); return; }
  const id=$('debtEditId').value;
  try{
    if(id) await api('/api/coop-debts/'+id,{method:'PUT',body});
    else await api('/api/coop-debts',{method:'POST',body});
    toast(id?'Borç güncellendi.':'Borç eklendi.');
    resetDebtForm(); loadCoopDebts();
  }catch(e){ err.textContent=e.message; err.classList.remove('hide'); }
}
function editDebt(id){
  const x=(window._debts||[]).find(d=>d.id==id); if(!x) return;
  $('debtEditId').value=x.id; $('debtCreditor').value=x.creditor; $('debtDescription').value=x.description||''; $('debtAmount').value=x.amount;
  $('debtSaveBtn').textContent='Güncelle'; $('debtCancelBtn').classList.remove('hide'); $('debtErr').classList.add('hide');
}
function resetDebtForm(){
  $('debtEditId').value=''; $('debtCreditor').value=''; $('debtDescription').value=''; $('debtAmount').value='';
  $('debtSaveBtn').textContent='Ekle'; $('debtCancelBtn').classList.add('hide'); $('debtErr').classList.add('hide');
}
async function delDebt(id){
  if(!confirm('Bu borç kaydını silmek istiyor musunuz?')) return;
  try{ await api('/api/coop-debts/'+id,{method:'DELETE'}); toast('Borç silindi.'); loadCoopDebts(); }
  catch(e){ toast(e.message,true); }
}

/* ================= ADMIN: DEMİRBAŞ LİSTESİ ================= */
async function loadFixedAssets(){
  window._assets=await api('/api/fixed-assets');
  renderAssetList();
}
function renderAssetList(){
  const q=normTr($('assetSearch').value.trim());
  const list=(window._assets||[]).filter(x=>!q || normTr(x.name).includes(q));
  $('assetList').innerHTML=list.map(x=>`
    <tr>
      <td>${esc(x.name)}</td>
      <td class="num ap-mono">${x.quantity}</td>
      <td class="ap-mono" style="color:var(--ap-muted)">${trDate(x.purchaseDate)}</td>
      <td class="num ap-mono">${fmt(x.purchaseAmount)}</td>
      <td>${esc(x.description)||'—'}</td>
      <td class="num">
        <div class="ap-actioncell">
          <button class="ap-act-edit" data-act="editasset" data-id="${x.id}">Düzenle</button>
          <button class="ap-act-del" data-act="delasset" data-id="${x.id}">Sil</button>
        </div>
      </td>
    </tr>`).join('') || `<tr><td colspan="6" class="muted" style="text-align:center;padding:1.2rem">Henüz demirbaş kaydı yok.</td></tr>`;
}
async function saveAsset(){
  const err=$('assetErr'); err.classList.add('hide');
  const body={
    name:$('assetName').value.trim(), quantity:parseFloat($('assetQuantity').value)||0,
    purchaseDate:$('assetPurchaseDate').value, purchaseAmount:parseFloat($('assetPurchaseAmount').value)||0,
    description:$('assetDescription').value.trim()
  };
  if(!body.name){ err.textContent='Demirbaş adı zorunludur.'; err.classList.remove('hide'); return; }
  if(!body.purchaseDate){ err.textContent='Alış tarihi zorunludur.'; err.classList.remove('hide'); return; }
  const id=$('assetEditId').value;
  try{
    if(id) await api('/api/fixed-assets/'+id,{method:'PUT',body});
    else await api('/api/fixed-assets',{method:'POST',body});
    toast(id?'Demirbaş güncellendi.':'Demirbaş eklendi.');
    resetAssetForm(); loadFixedAssets();
  }catch(e){ err.textContent=e.message; err.classList.remove('hide'); }
}
function editAsset(id){
  const x=(window._assets||[]).find(a=>a.id==id); if(!x) return;
  $('assetEditId').value=x.id; $('assetName').value=x.name; $('assetQuantity').value=x.quantity;
  $('assetPurchaseDate').value=x.purchaseDate; $('assetPurchaseAmount').value=x.purchaseAmount; $('assetDescription').value=x.description||'';
  $('assetSaveBtn').textContent='Güncelle'; $('assetCancelBtn').classList.remove('hide'); $('assetErr').classList.add('hide');
}
function resetAssetForm(){
  $('assetEditId').value=''; $('assetName').value=''; $('assetQuantity').value='';
  $('assetPurchaseDate').value=''; $('assetPurchaseAmount').value=''; $('assetDescription').value='';
  $('assetSaveBtn').textContent='Ekle'; $('assetCancelBtn').classList.add('hide'); $('assetErr').classList.add('hide');
}
async function delAsset(id){
  if(!confirm('Bu demirbaş kaydını silmek istiyor musunuz?')) return;
  try{ await api('/api/fixed-assets/'+id,{method:'DELETE'}); toast('Demirbaş silindi.'); loadFixedAssets(); }
  catch(e){ toast(e.message,true); }
}

/* ================= OLAY BAĞLAMA ================= */
$('loginBtn').onclick=login;
$('logoutBtn').onclick=logout;
$('loginUser').addEventListener('keydown',e=>{if(e.key==='Enter')login();});
$('loginPass').addEventListener('keydown',e=>{if(e.key==='Enter')login();});

document.querySelectorAll('.ap-navitem').forEach(t=>t.onclick=()=>switchTab(t.dataset.tab));
document.querySelectorAll('.ap-subtab').forEach(t=>t.onclick=()=>switchSubtab(t.dataset.subtab));
$('saveUserBtn').onclick=saveUser;
$('resetUserBtn').onclick=resetUserForm;
$('userSearch').addEventListener('input',renderUserTable);
$('txUserFilter').addEventListener('input',renderTxUserOptions);
$('txKindBorc').onclick=()=>setTxKind('borc');
$('txKindOdeme').onclick=()=>setTxKind('odeme');
$('addTxBtn').onclick=addTx;
$('btConfirmCheck').addEventListener('change',onBulkCheckToggle);
$('btScheduleCheck').addEventListener('change',onBulkScheduleToggle);
$('btScheduleTable').addEventListener('click',e=>{
  const id=e.target.dataset.id;
  if(id) deleteScheduledBulkDebt(Number(id));
});
$('bulkBtn').onclick=openBulkModal;
$('bulkPayTemplateBtn').onclick=()=>apiBlob('/api/bulk-payment-template','toplu-odeme-sablonu.xlsx');
$('bulkPayUploadBtn').onclick=uploadBulkPayments;
$('bankParseBtn').onclick=parseBankFile;
$('bankImportBtn').onclick=doBankImport;
$('bulkModalCancel').onclick=()=>$('bulkModal').classList.add('hide');
$('bulkModalConfirm').onclick=confirmBulkDebt;
$('deleteModalCancel').onclick=()=>{ DELETE_TARGET=null; $('deleteModal').classList.add('hide'); };
$('deleteModalConfirm').onclick=confirmDeleteUser;
$('paramSaveBtn').onclick=saveParamItem;
$('paramCancelBtn').onclick=resetParamForm;
$('txTypeSaveBtn').onclick=saveTxType;
$('txTypeCancelBtn').onclick=resetTxTypeForm;
$('assigneeSaveBtn').onclick=saveAssignee;
$('assigneeCancelBtn').onclick=resetAssigneeForm;
$('assigneeList').addEventListener('click',e=>{
  const id=Number(e.target.dataset.id); if(!id) return;
  if(e.target.dataset.act==='edit') editAssignee(id);
  else if(e.target.dataset.act==='del') delAssignee(id);
});
$('taskSaveBtn').onclick=saveTask;
$('taskCancelBtn').onclick=resetTaskForm;
$('taskList').addEventListener('click',e=>{
  const id=Number(e.target.dataset.id); if(!id) return;
  const act=e.target.dataset.act;
  if(act==='edit') editTask(id);
  else if(act==='del') delTask(id);
  else if(act==='toggle') toggleTaskStatus(id);
});
$('taskFileUploadBtn').onclick=uploadTaskFile;
$('taskFilesList').addEventListener('click',e=>{
  const a=e.target.closest('[data-id]'); if(!a) return;
  const id=Number(a.dataset.id); if(!id) return;
  if(a.dataset.act==='dl'){ e.preventDefault(); downloadTaskFile(id); }
  else if(a.dataset.act==='delfile') deleteTaskFile(id);
});
$('taskSearch').addEventListener('input',renderTaskList);
$('taskFilterAssignee').addEventListener('change',renderTaskList);
$('taskFilterPriority').addEventListener('change',renderTaskList);
$('taskFilterStatus').addEventListener('change',renderTaskList);
$('taskOnlyMine').addEventListener('change',renderTaskList);
$('dashCrmGoBtn').onclick=()=>switchTab('crm');
$('mailSettingsSaveBtn').onclick=saveMailSettings;
$('aiSettingsSaveBtn').onclick=saveAiSettings;
$('aiAskBtn').onclick=()=>askAi($('aiQuestion').value);
$('aiQuestion').addEventListener('keydown',e=>{if(e.key==='Enter')askAi($('aiQuestion').value);});
$('aiExamples').addEventListener('click',e=>{
  const b=e.target.closest('.ai-chip'); if(!b) return;
  askAi(b.textContent);
});
$('aiConversation').addEventListener('click',e=>{
  const btn=e.target.closest('button'); if(!btn) return;
  const block=e.target.closest('.ai-qa'); if(!block) return;
  const idx=Number(block.dataset.idx);
  if(btn.dataset.act==='ai-excel') aiExportExcel(idx);
  else if(btn.dataset.act==='ai-pdf') aiExportPdf(idx);
  else if(btn.dataset.act==='ai-email'){
    const wrap=btn.closest('.ai-actions');
    const emailInput=wrap.querySelector('.ai-email-input');
    const msgEl=wrap.querySelector('.ai-msg');
    aiEmailReport(idx, emailInput.value.trim(), msgEl, 'excel');
  }
});
document.querySelectorAll('.ap-token').forEach(b=>b.onclick=()=>{
  const target=$(b.dataset.target||'reminderBody');
  target.value += ((target.value.length&&!target.value.endsWith(' '))?' ':'') + b.dataset.token;
});
$('exportSummaryBtn').onclick=()=>apiBlob('/api/export/summary','uye-ozet.xlsx');
$('sendRemindersBtn').onclick=sendReminders;
$('mExportBtn').onclick=()=>apiBlob('/api/me/export','aidat-defterim.xlsx');
$('mContactSaveBtn').onclick=saveMyContact;
$('mLedger').addEventListener('click',e=>{
  const b=e.target.closest('[data-act="mreceipt"]'); if(!b) return;
  apiBlob('/api/receipts/by-tx/'+b.dataset.id+'/pdf','makbuz-'+b.dataset.id+'.pdf');
});
$('mFinanceToggle').addEventListener('click',toggleMyFinance);
document.querySelectorAll('.mv-subtab').forEach(t=>t.onclick=()=>switchMySub(t.dataset.msub));
$('mExpYear').addEventListener('change',renderMyExpenseTable);
$('mExpMonth').addEventListener('change',renderMyExpenseTable);
$('mToolExcel').onclick=()=>apiBlob('/api/me/export','aidat-defterim.xlsx');
$('mToolPrint').onclick=()=>{
  const now=new Date();
  $('mPrintHeader').textContent=`Gazi City Kooperatifi — ${ME.name} (${ME.kod||''}) — Hesap Hareket Dökümü — ${String(now.getDate()).padStart(2,'0')}.${String(now.getMonth()+1).padStart(2,'0')}.${now.getFullYear()}`;
  document.body.classList.add('mv-printing-ledger');
  window.print();
};
window.addEventListener('afterprint',()=>document.body.classList.remove('mv-printing-ledger'));
$('mToolMail').onclick=async()=>{
  if(!ME.email){
    toast('E-posta gönderebilmek için önce İletişim Bilgilerim bölümünden e-posta adresinizi girip kaydetmeniz gerekiyor.',true);
    $('mEmail').focus();
    return;
  }
  const btn=$('mToolMail'); const orig=btn.innerHTML;
  btn.disabled=true; btn.innerHTML='<span>✉</span> Gönderiliyor...';
  try{
    await api('/api/me/ledger/email',{method:'POST'});
    toast(`✉ Hareket dökümünüz ${ME.email} adresine gönderildi.`);
  }catch(e){ toast(e.message,true); }
  finally{ btn.disabled=false; btn.innerHTML=orig; }
};

/* -- E-posta Bildirim: Toplu Mail Gönderimi -- */
$('bulkMailSearch').addEventListener('input',renderMailMemberList);
$('bulkMailSelectAll').onclick=()=>{ window._mailChecked=new Set((window._mailMembers||[]).map(m=>m.id)); renderMailMemberList(); };
$('bulkMailSelectNone').onclick=()=>{ window._mailChecked=new Set(); renderMailMemberList(); };
$('bulkMailList').addEventListener('change',e=>{
  const cb=e.target.closest('input[type="checkbox"]'); if(!cb) return;
  const id=Number(cb.dataset.id);
  window._mailChecked=window._mailChecked||new Set();
  if(cb.checked) window._mailChecked.add(id); else window._mailChecked.delete(id);
  updateMailCount();
});
$('bulkMailSendBtn').onclick=sendBulkMail;

/* -- E-posta Bildirim: Mail Şablonları -- */
$('tplNewBtn').onclick=newTplForm;
$('tplSaveBtn').onclick=saveTpl;
$('tplCancelBtn').onclick=newTplForm;
$('tplDeleteBtn').onclick=deleteTpl;
$('tplList').addEventListener('click',e=>{
  const item=e.target.closest('.ap-tpl-item'); if(!item) return;
  editTplForm(item.dataset.id);
});

/* -- E-posta Bildirim: Toplu Makbuz Gönderimi -- */
$('rcptListBtn').onclick=listReceipts;
$('rcptSettingsSaveBtn').onclick=saveReceiptSettings;
$('rcptSendBtn').onclick=sendReceiptBulk;
$('rcptTable').addEventListener('click',e=>{
  const b=e.target.closest('[data-act="rcptview"]'); if(!b) return;
  apiBlob('/api/receipts/by-tx/'+b.dataset.id+'/pdf','makbuz-'+b.dataset.id+'.pdf');
});

/* -- Yedekleme -- */
$('bkFrequency').addEventListener('change', toggleBkDayOfWeek);
$('bkSaveBtn').onclick=saveBackupSettings;
$('backupNowLocalBtn').onclick=()=>backupNow(true,false);
$('backupNowDriveBtn').onclick=()=>backupNow(false,true);
$('backupLocalTable').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  if(b.dataset.act==='dlbackup') apiBlob('/api/backup/download/'+encodeURIComponent(b.dataset.name), b.dataset.name);
  else if(b.dataset.act==='restorelocal') restoreLocal(b.dataset.name);
});
$('backupDriveTable').addEventListener('click',e=>{
  const b=e.target.closest('[data-act="restoredrive"]'); if(!b) return;
  restoreDrive(b.dataset.id, b.dataset.name);
});
$('restoreUploadBtn').onclick=()=>$('restoreFileInput').click();
$('restoreFileInput').addEventListener('change',e=>{
  const f=e.target.files[0]; if(f) restoreUpload(f); e.target.value='';
});
$('gdSaveBtn').onclick=saveGoogleDriveSettings;
$('gdConnectBtn').onclick=connectGoogleDrive;
$('gdDisconnectBtn').onclick=disconnectGoogleDrive;

/* -- Kooperatif Daireleri -- */
$('unitSaveBtn').onclick=saveUnit;
$('unitCancelBtn').onclick=resetUnitForm;
$('unitSearch').addEventListener('input',renderUnitList);
$('unitList').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  const id=b.dataset.id;
  if(b.dataset.act==='editunit') editUnit(id);
  else if(b.dataset.act==='delunit') delUnit(id);
});

/* -- Gider Takibi -- */
$('expSaveBtn').onclick=saveExpense;
$('expCancelBtn').onclick=resetExpenseForm;
$('expSearch').addEventListener('input',renderExpenseList);
$('expList').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  const id=b.dataset.id;
  if(b.dataset.act==='editexp') editExpense(id);
  else if(b.dataset.act==='delexp') delExpense(id);
});

/* -- Kooperatif Borçları -- */
$('debtSaveBtn').onclick=saveDebt;
$('debtCancelBtn').onclick=resetDebtForm;
$('debtSearch').addEventListener('input',renderDebtList);
$('debtList').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  const id=b.dataset.id;
  if(b.dataset.act==='editdebt') editDebt(id);
  else if(b.dataset.act==='deldebt') delDebt(id);
});

/* -- Demirbaş Listesi -- */
$('assetSaveBtn').onclick=saveAsset;
$('assetCancelBtn').onclick=resetAssetForm;
$('assetSearch').addEventListener('input',renderAssetList);
$('assetList').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  const id=b.dataset.id;
  if(b.dataset.act==='editasset') editAsset(id);
  else if(b.dataset.act==='delasset') delAsset(id);
});
$('mThemeBtn').onclick=toggleMemberTheme;
$('mLogoutBtn').onclick=logout;
$('memberExcelBtn').onclick=()=>{ if(CURRENT_TX_USER) apiBlob('/api/export/member/'+CURRENT_TX_USER,'uye-defter.xlsx'); };

// tablo içi butonlar (event delegation)
$('userTable').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  const id=b.dataset.id;
  if(b.dataset.act==='edit') editUser(id);
  else if(b.dataset.act==='del') delUser(id);
  else if(b.dataset.act==='tx') openTxForUser(id);
});
$('txTable').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  if(b.dataset.act==='deltx') delTx(b.dataset.id);
  else if(b.dataset.act==='rcpttx') apiBlob('/api/receipts/by-tx/'+b.dataset.id+'/pdf','makbuz-'+b.dataset.id+'.pdf');
});
$('paramList').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  const id=b.dataset.id;
  if(b.dataset.act==='editparam') editParamItem(id);
  else if(b.dataset.act==='delparam') delParamItem(id);
});
$('txTypeList').addEventListener('click',e=>{
  const b=e.target.closest('button'); if(!b) return;
  const id=b.dataset.id;
  if(b.dataset.act==='edittxtype') editTxType(id);
  else if(b.dataset.act==='deltxtype') delTxType(id);
});
$('txUserList').addEventListener('click',e=>{
  const item=e.target.closest('.ap-memberitem'); if(!item) return;
  selectTxUser(Number(item.dataset.id));
});

/* ================= OTURUM DEVAMI ================= */
(async ()=>{
  if(TOKEN){
    try{ ME=await api('/api/me'); showApp(); }
    catch(e){ logout(); }
  }
})();
