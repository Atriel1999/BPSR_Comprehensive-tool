-- Skyward (Nanmu) mode of Wind Knight. How mode files work: host.lua in this folder.
--
-- Start of a fight: imagines, ultimate, then Falcon Toss and the order below.
-- Order (guide of whoisaqua, chapter 5): gather to sharp 3 + step 1, Sharp Impact, Edge x1, Skyfall x1, Falcon Strike,
-- gather to step 2, Edge x2. Every Edge goes out with Chasing Step up.
local SKY, IMPACT, EDGE, FALCON, STRIKE, GALE = 1419, 1431, 1424, 1425, 1433, 1420
local ULT = { [1410] = true, [1426] = true }          -- first part only, 1409 is the second part and is never pressed
local IGOREUS = 3969
local B_WIND, B_STEP, B_GALE, B_INSPIRE, B_IGOREUS = 2205161, 2205211, 31201, 31602, 2110138

local EDGE_COST = 3
local PAIR_SHARP = 5        -- sharp wanted before the two Edges (one comes back when Chasing Step is used)
local PENDING = 700         -- ms a Skyfall may take until its sharp and step arrive
local WIND_ENDS = 2500      -- ms of Wind Fury left: spend what is there
local IMAGINE_GAP = 20000   -- ms between two presses that went out of the same imagine
local STUCK = 1500          -- ms a skill is asked for without starting: leave it out for STUCK_REST and go on
local STUCK_REST = 3000
local USE_FALCON = false     -- Falcon Toss (0.76 s, leaps 7 m, 40 courage) left out, Skyfall (0.31 s) instead; Falcon Strike stays
local GALE_SEEN = 2000       -- ms after Galeform went out in which its buff may still be missing
local NEW_FIGHT = 8000       -- ms without a look: the next one is the start of a fight
local ULT_FIRST = true      -- ultimate before the imagines; false = imagines first, as in the guide
local ULT_WAIT = 8          -- s the ultimate waits for the crit imagine; further away it is used on cooldown

local NAME = { [SKY] = '공중 반격', [IMPACT] = '예리한 찌르기', [EDGE] = '찰나', [FALCON] = '팔콘 토스', [STRIKE] = '팔콘 토스・극', [GALE] = '비범한 풍모' }

local C
local last = -1e9             -- kept over breaks, like the imagines that went out
local images = {}
local function fresh()
  C = { n = 0, sky = false, cost = 3500, cour = nil, sharp = 0, step = 0, wind = 0, pend = -1e9, psharp = 0, pstep = 0, impactAt = -1e9, impactReady = false, edgeAt = -1e9, galeAt = -1e9, image = images, open = false, first = false, want = 0, since = 0, block = {} }
end
fresh()

local function step(s)
  if s.reset then local cost = C.cost; fresh(); C.cost = cost end
  local log = {}
  if s.reset and s.now - last > NEW_FIGHT then C.open, C.first = true, true; log[1] = 'OPENING' end
  last = s.now
  local function note(m) log[#log + 1] = m end
  local now, sharp, cour = s.now, math.max(0, s.res.sharp), s.res.cour
  if cour < 0 then return 0, 0, '용기 조회 불가' end
  local function buff(id) local b = s.buffs[id]; return b and b.n or 0, b and b.left or 0 end
  local step = buff(B_STEP)
  local wn, wind = buff(B_WIND)
  if wn == 0 then wind = 0 end

  -- where each skill sits right now (keys 1-5 are slots 2-5 and 9, the ultimate 6, the imagines 7 and 8)
  local at = {}
  local ultSlot
  for slot, d in pairs(s.slots) do
    if slot ~= 7 and slot ~= 8 then
      at[d.id] = slot
      if ULT[d.id] then ultSlot = slot end
    end
  end
  if s.skill == GALE then C.galeAt = now end
  local function galed() return buff(B_GALE) > 0 or now - C.galeAt < GALE_SEEN end
  local function ready(id) local k = at[id]; return k ~= nil and not s.slots[k].cd and (C.block[id] or 0) < now end

  -- what happened since the last look
  if C.cour then
    local paid = C.cour - cour
    if paid >= 1200 then
      if s.skill == SKY or (s.skill ~= FALCON and C.want == SKY) then
        if paid <= 3600 then C.cost = paid < 2600 and 1750 or 3500 end
        C.sky = true
      end
      C.pend, C.psharp, C.pstep = now, sharp, step
      note('paid ' .. math.floor(paid / 100))
    end
    if C.sharp - sharp >= 2 and (s.skill == EDGE or now - C.edgeAt < 1500) then
      C.n = C.n + 1
      C.first = false
      if C.n == 1 then C.sky = false end
      note('edge ' .. C.n .. ' step=' .. C.step)
    end
  end
  local impactReady = ready(IMPACT)
  if C.impactReady and not impactReady and (s.skill == IMPACT or C.want == IMPACT) then
    C.impactAt, C.n, C.sky = now, 0, false
    note('impact')
  elseif wind > C.wind + 2000 and now - C.impactAt > 2000 then
    C.n, C.sky = 0, false
    note('wind')
  end
  C.impactReady = impactReady
  if C.pend > 0 and ((sharp > C.psharp or sharp >= 6) and (step > C.pstep or step >= 2)) then C.pend = -1e9 end
  C.cour, C.sharp, C.step, C.wind = cour, sharp, step, wind

  local pending = now - C.pend < PENDING
  -- what the running Skyfall is going to bring
  local sharpSoon = pending and math.max(sharp, math.min(6, C.psharp + 1)) or sharp
  local stepSoon = pending and math.max(step, math.min(2, C.pstep + 1)) or step

  local function press(id, why)
    if not at[id] or (C.block[id] or 0) >= now then return 0, 0, '대기' end
    return at[id], id, why
  end
  local function gather(start)
    if USE_FALCON and start and at[FALCON] and ready(FALCON) and cour >= 4000 then return press(FALCON, 'gather') end
    if cour < C.cost then
      if ready(GALE) and not galed() then return press(GALE, 'courage') end
      return 0, 0, '용기 모으는 중'
    end
    return press(SKY, 'gather')
  end
  -- gather until there is enough, then do it; while the last hit is still on its way, wait for it instead of hitting again
  local function reach(needSharp, needStep, start, go)
    if sharp >= needSharp and step >= needStep then return go() end
    if pending and sharpSoon >= needSharp and stepSoon >= needStep then return 0, 0, '적중 확인 중' end
    return gather(start)
  end
  local winded = wind > 0 or now - C.impactAt < 1500
  local function edge()
    if winded and ready(GALE) and not galed() then return press(GALE, 'before edge') end
    return press(EDGE, 'edge')
  end

  for slot = 7, 8 do
    local d = s.slots[slot]
    if d and d.id > 0 and s.skill == d.id then C.image[d.id] = now end
  end

  local function pick()
    -- imagines and the ultimate: first thing in a fight, later inside Wind Fury before the pair of Edges
    if C.open or (winded and wind > 6000 and C.n <= 1) then
      local function imagine()
        for slot = 7, 8 do
          local d = s.slots[slot]
          if d and d.id > 0 and not d.cd and (C.block[d.id] or 0) < now and now - (C.image[d.id] or -1e9) > IMAGINE_GAP and not (d.id == IGOREUS and buff(B_IGOREUS) > 0) then
            return slot, d.id, 'imagine'
          end
        end
      end
      local function ult()
        local soon = false
        for slot = 7, 8 do
          local d = s.slots[slot]
          if d and d.id > 0 and d.id ~= IGOREUS and d.cd and d.left > 0 and d.left <= ULT_WAIT then soon = true end
        end
        if ultSlot and ready(s.slots[ultSlot].id) and not soon and buff(B_INSPIRE) == 0 then return ultSlot, s.slots[ultSlot].id, 'ult' end
      end
      local a, b = imagine, ult
      if ULT_FIRST then a, b = ult, imagine end
      local slot, id, why = a()
      if not slot then slot, id, why = b() end
      if slot then return slot, id, why end
      C.open = false
    end
    if not winded or C.n >= 3 then
      if impactReady then return reach(EDGE_COST, 1, true, function() return press(IMPACT, 'open') end) end
      return reach(EDGE_COST, 1, true, edge)
    end
    if C.n == 0 or C.n == 2 then return reach(EDGE_COST, 1, C.first, edge) end
    if wind > 0 and wind < WIND_ENDS and sharp >= EDGE_COST and step >= 1 then return edge() end
    if at[STRIKE] and ready(STRIKE) then
      if not C.sky and cour >= C.cost then return press(SKY, 'before strike') end
      return press(STRIKE, 'strike')
    end
    return reach(PAIR_SHARP, 2, false, edge)
  end

  local slot, want, why = pick()
  if want == EDGE then C.edgeAt = now end
  if want ~= C.want then
    note(string.format('NEXT %d %s | n=%d sharp=%d step=%d cour=%d wind=%d', want, why, C.n, sharp, step, math.floor(cour / 100), math.floor(wind / 100)))
  end
  if want ~= C.want or want == 0 or s.skill == want then C.since = now end
  if want ~= 0 and now - C.since > STUCK then
    C.block[want], C.since = now + STUCK_REST, now
    note('STUCK ' .. want)
  end
  C.want = want
  local label = want == 0 and why or NAME[want] or (slot >= 7 and '이매진') or '궁극기'
  return slot, want, label, table.concat(log, '\n')
end

rawset(_G, '__auto_mode', {
  name = { '난무 모드', 'Skyward mode', '乱風モード' },
  help = {
    { '윈드 나이트 난무의 스킬 순서를 대신 정합니다.', 'Picks the skill order for Skyward Wind Knight.', 'ゲイルランサー(乱風)のスキル順を自動で決めます。' },
    { '용기, 예리함, 추격 신법을 보고 고릅니다.', 'It looks at Courage, Sharp and Chasing Step.', '勇心・鋭利・追撃身法を見て選びます。' },
    { '게임 자동전투 설정은 평타만 켜 두세요.', 'In the game\'s Auto Battle settings, keep only normal attack on.', 'ゲームのオートバトル設定は通常攻撃だけオンにしてください。' },
    { 'H를 켜고 몬스터를 타겟으로 잡으면 시작합니다.', 'Starts when H is on and a monster is targeted.', 'Hをオンにしてモンスターをターゲットすると始まります。' },
    { '숫자 키, WASD, 점프를 누르는 동안에는 멈춥니다.', 'Pauses while number keys, WASD or jump are held.', '数字キー、WASD、ジャンプを押している間は止まります。' },
  },
  needs = { SKY, EDGE },
  res = { cour = 14011, sharp = 14001 },
  watch = { 'sharp' },
  buffs = { B_WIND, B_STEP, B_GALE, B_INSPIRE, B_IGOREUS },
  words = {
    ['공중 반격'] = { 'Skyfall', '飛燕乱' },
    ['예리한 찌르기'] = { 'Sharp Impact', '鋭利衝' },
    ['찰나'] = { 'Instant Edge', '刹那' },
    ['팔콘 토스'] = { 'Falcon Toss', '飛鳥投' },
    ['팔콘 토스・극'] = { 'Falcon Strike', '飛鳥投・極' },
    ['비범한 풍모'] = { 'Galeform', '風姿卓絶' },
    ['궁극기'] = { 'Ultimate', 'アルティメット' },
    ['이매진'] = { 'Imagine', 'イマジン' },
    ['용기 모으는 중'] = { 'gathering Courage', '勇心を溜めています' },
    ['적중 확인 중'] = { 'waiting for the hit', '命中を確認中' },
    ['용기 조회 불가'] = { 'cannot read Courage', '勇心を取得できません' },
    ['대기'] = { 'waiting', '待機' },
  },
  switches = {
    { key = 'follow', on = true, stop = { { 141901, 3 } },      -- stage 3 = the jump back
      name = { '공중 반격 후속 끄기', 'Skip Skyfall follow-up', '飛燕乱の追加動作なし' },
      help = {
        { '공중 반격 뒤 뒤로 뛰는 동작을 하지 않습니다.', 'No jump back after Skyfall.', '飛燕乱の後に後ろへ跳ぶ動作をしません。' },
        { '난무 모드가 켜져 있을 때만 작동합니다.', 'Works only while Skyward mode is on.', '乱風モードがオンの時だけ動作します。' },
        { '직접 누른 공중 반격에도 적용됩니다.', 'Also applies when you press Skyfall yourself.', '手動の飛燕乱にも適用されます。' },
        { '대미지와 용기 소모는 그대로입니다.', 'Damage and Courage cost stay the same.', 'ダメージと勇心消費は変わりません。' },
        { '끄면 게임 원래 동작으로 돌아갑니다.', 'Off: the game\'s own motion.', 'オフにすると元の動作に戻ります。' },
      } },
    { key = 'air', on = true, air = { SKY },
      name = { '공중 반격 첫 점프 끄기', 'Skip Skyfall first leap', '飛燕乱の最初のジャンプなし' },
      help = {
        { '땅에서 써도 처음에 뛰어오르지 않습니다.', 'No leap at the start, even on the ground.', '地上で使っても最初に跳び上がりません。' },
        { '공중에서 쓸 때와 같은 동작으로 나갑니다.', 'Plays the same motion as in the air.', '空中で使った時と同じ動作になります。' },
        { '난무 모드가 켜져 있을 때만 작동합니다.', 'Works only while Skyward mode is on.', '乱風モードがオンの時だけ動作します。' },
        { '직접 누른 공중 반격에도 적용됩니다.', 'Also applies when you press Skyfall yourself.', '手動の飛燕乱にも適用されます。' },
        { '끄면 게임 원래 동작으로 돌아갑니다.', 'Off: the game\'s own motion.', 'オフにすると元の動作に戻ります。' },
      } },
    { key = 'airedge', on = true, air = { EDGE },
      name = { '찰나도 제자리에서', 'Instant Edge without leap', '刹那もその場で' },
      help = {
        { '땅에서 써도 뛰어오르지 않고 바로 칩니다.', 'Strikes at once on the ground, without leaping.', '地上でも跳ばずにすぐ攻撃します。' },
        { '공중에서 쓸 때와 같은 동작으로 나갑니다.', 'Plays the same motion as in the air.', '空中で使った時と同じ動作になります。' },
        { '타수와 토네이도 수가 줄어들 수 있습니다.', 'It may hit less and make fewer tornadoes.', 'ヒット数と竜巻の数が減ることがあります。' },
        { '난무 모드가 켜져 있을 때만 작동합니다.', 'Works only while Skyward mode is on.', '乱風モードがオンの時だけ動作します。' },
        { '끄면 게임 원래 동작으로 돌아갑니다.', 'Off: the game\'s own motion.', 'オフにすると元の動作に戻ります。' },
      } },
  },
  step = step,
})
