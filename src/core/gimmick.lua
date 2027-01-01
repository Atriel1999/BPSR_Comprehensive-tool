-- Dungeon gimmick guide of the toolkit (C# side: Gimmick.cs, which calls __gg.* four times a second and only in the right dungeon).
-- Taken from the run scripts tested in the game on 12-29 and 12-30 (run_nabo_ping_wilda_marks.lua, run_wilda_chat.lua).
local G = {}
rawset(_G, '__gg', G)
local function S(v) local ok, s = pcall(tostring, v) return ok and s or '?' end
local function C(v) return (S(v):gsub('[%c]', ' ')) end
local function N(v) return tonumber(S(v)) end
local function get(o, f) local ok, v = pcall(function() return o[f] end) if ok then return v end end
local EM = Z.EntityMgr
local function clock() local ok, v = pcall(function() return Z.TimeTools.Now() end) return ok and N(v) or 0 end
local function byUuid(u) local ok, e = pcall(function() return EM:GetEntity(u) end) if ok then return e end end
local function xyz(p)
  if not p then return end
  local x, y, z = N(get(p, 'x') or get(p, 1)), N(get(p, 'y') or get(p, 2)), N(get(p, 'z') or get(p, 3))
  if x and y and z then return { x, y, z } end
end
local function posOf(e)
  if not e then return end
  local ok, p = pcall(function() return e:GetLocalAttrVirtualPos() end)
  return ok and xyz(p) or nil
end
local function coro(fn) Z.CoroUtil.create_coro_xpcall(fn)() end

---------------------------------------------------------------- Wilda
-- Four people (not the tank) carry three black/white marks over the head, one column is locked. Two people go in together: each gets
-- the other's colours column by column and keeps only the own locked column (fits all 22 swaps recorded 12-30). Goal: one colour each.
do
  local people = {}
  local function refresh()
    local l, me = {}, get(EM, 'PlayerEnt')
    if me then l[1] = { me = true, e = me } end
    pcall(function()
      for _, m in pairs(Z.VMMgr.GetVM('team').GetMemDataNotContainSelf()) do
        local cid = N(get(m, 'charId'))
        local e = cid and byUuid(cid * 65536 + 640)
        if e then
          local nm = get(m, 'name') or get(get(get(m, 'socialData') or {}, 'basicData') or {}, 'name') or string.format('%.0f', cid)
          l[#l + 1] = { name = C(nm), e = e }
        end
      end
    end)
    for i, x in ipairs(l) do x.p, x.uuid, x.i = posOf(x.e), S(get(x.e, 'Uuid')), i end
    people = l
  end

  -- Fewest rounds, then fewest swaps. Two pairs may go in at the same time (six places on the floor).
  local ROUND = { { { 1, 2 } }, { { 1, 3 } }, { { 1, 4 } }, { { 2, 3 } }, { { 2, 4 } }, { { 3, 4 } },
    { { 1, 2 }, { 3, 4 } }, { { 1, 3 }, { 2, 4 } }, { { 1, 4 }, { 2, 3 } } }
  local function key(c) return table.concat(c[1]) .. table.concat(c[2]) .. table.concat(c[3]) .. table.concat(c[4]) end
  local function swap(c, lock, p)
    local a, b, n = p[1], p[2], { c[1], c[2], c[3], c[4] }
    n[a], n[b] = { c[a][1], c[a][2], c[a][3] }, { c[b][1], c[b][2], c[b][3] }
    for k = 1, 3 do
      if k ~= lock[a] then n[a][k] = c[b][k] end
      if k ~= lock[b] then n[b][k] = c[a][k] end
    end
    return n
  end
  local function fine(c)
    for i = 1, 4 do if c[i][1] ~= c[i][2] or c[i][2] ~= c[i][3] then return false end end
    return true
  end
  local function solve(cols, lock)
    if fine(cols) then return {} end
    local seen, cur = { [key(cols)] = true }, { { c = cols, n = 0 } }
    while #cur > 0 do
      local nx, by, best = {}, {}, nil
      for _, s in ipairs(cur) do
        for _, m in ipairs(ROUND) do
          local c = s.c
          for _, p in ipairs(m) do c = swap(c, lock, p) end
          local k = key(c)
          if not seen[k] then
            local o = by[k]
            if not o then o = { c = c, n = 99 }; by[k] = o; nx[#nx + 1] = o end
            if s.n + #m < o.n then o.n, o.m, o.from = s.n + #m, m, s end
          end
        end
      end
      for _, s in ipairs(nx) do
        seen[key(s.c)] = true
        if fine(s.c) and (not best or s.n < best.n) then best = s end
      end
      if best then
        local path = {}
        while best.m do table.insert(path, 1, best.m); best = best.from end
        return path
      end
      cur = nx
    end
  end

  -- local and/or party chat (only when switched on): WAIT ms after the marks, once more if somebody goes in differently
  local WAIT = 1000
  local chat = { sent = 0, last = 0, expect = {} }
  local function myName() local v; pcall(function() v = Z.ContainerMgr.CharSerialize.charBase.name end) return v and C(v) or '?' end
  local function send(text, where)
    chat.sent, chat.last = chat.sent + 1, clock()
    G.said = text
    local vm, cs = Z.VMMgr.GetVM('chat_main'), Z.CancelSource.Rent()
    coro(function()
      local l = {}
      if where % 2 == 1 then l[#l + 1] = { 'local', E.ChatChannelType.EChannelScene } end
      if where >= 2 then l[#l + 1] = { 'party', E.ChatChannelType.EChannelTeam } end
      for _, c in ipairs(l) do
        local o, r = pcall(function() return vm.AsyncSendMessage(c[2], 0, text, E.ChitChatMsgType.EChatMsgTextMessage, nil, cs:CreateToken()) end)
        G.sent = (G.sent and G.sent .. ', ' or '') .. c[1] .. ' ' .. S(o) .. ' ' .. C(r)
      end
    end)
  end
  -- every state that may be seen while the plan is carried out, each round's pairs in any order
  local function follow(cols, lock, p)
    local set, c = { [key(cols)] = true }, cols
    for _, m in ipairs(p) do
      for _, q in ipairs(m) do set[key(swap(c, lock, q))] = true end
      for _, q in ipairs(m) do c = swap(c, lock, q) end
      set[key(c)] = true
    end
    return set
  end
  local function talk(st, where)
    local now = clock()
    if not st then
      chat.gone = chat.gone or now
      if now - chat.gone > 5000 and chat.first then chat = { sent = 0, last = chat.last, expect = {} } end
      return
    end
    chat.gone = nil
    if not st.path then return end -- a cell is still missing, or no answer
    if not chat.first then chat.first, chat.due = now, now + WAIT end
    if chat.sent > 0 and not chat.due and chat.sent < 2 and #st.path > 0 and not chat.expect[st.key] then
      chat.due = math.max(now + 1000, chat.last + 5500)
    end
    if not chat.due or now < chat.due then return end
    chat.due = nil
    if #st.path == 0 or (chat.sent > 0 and chat.expect[st.key]) or now - chat.first > 20000 then return end
    chat.expect = follow(st.cols, st.lock, st.path)
    send(st.text, where)
  end

  local shown, cur = '', nil
  local function column(d) return d < -0.15 and 1 or d > 0.15 and 3 or 2 end
  local function read(t)
    local got, given = {}, false
    -- the game gives -0.3 / 0 / 0.3 as the cell; when any mark has one, a 0 is really the middle
    for v in t:gmatch('dianming[^|]*|[^|]*|[^|]*|[^|]*|([^|]*)|') do if (N(v) or 0) ~= 0 then given = true end end
    for line in t:gmatch('[^;]+') do
      local f = {}
      for v in (line .. '|'):gmatch('([^|]*)|') do f[#f + 1] = v end
      local color = f[2]:find('white', 1, true) and 'W' or f[2]:find('black', 1, true) and 'B' or f[2]:find('lock', 1, true) and 'L'
      local ox, x, z = N(f[6]) or 0, N(f[7]) or 0, N(f[9]) or 0
      if color then
        local who
        for _, u in ipairs({ f[3], f[5], f[4] }) do
          for _, m in ipairs(people) do if not who and u ~= '0' and m.uuid == u then who = m end end
        end
        if not who then
          local best = 2
          for _, m in ipairs(people) do
            local d = m.p and math.sqrt((x - m.p[1]) ^ 2 + (z - m.p[3]) ^ 2)
            if d and d < best then who, best = m, d end
          end
        end
        if who then
          local g = got[who.i] or { who = who, u = {} }
          got[who.i] = g
          -- the offset given by the game, else the place next to the head
          local c = column((given or ox ~= 0) and ox or (who.p and x - who.p[1] or 0))
          if color == 'L' then g.lock = c
          elseif not g.u[c] or g.u[c] < N(f[1]) then g.u[c] = N(f[1]); g[c] = color end
        end
      end
    end
    local l = {}
    for i = 1, #people do if got[i] then l[#l + 1] = got[i] end end
    local s, full = {}, #l == 4
    for _, g in ipairs(l) do
      for c = 1, 3 do if not g[c] then full = false end end
      if not g.lock then full = false end
      s[#s + 1] = g.who.uuid .. S(g[1]) .. S(g[2]) .. S(g[3]) .. S(g.lock)
    end
    local now = table.concat(s, '/')
    if now == shown then return end
    shown, cur = now, nil
    G.text = ''
    if not full then return end
    local cols, lock = {}, {}
    for i, g in ipairs(l) do cols[i], lock[i] = { g[1], g[2], g[3] }, g.lock end
    local p = solve(cols, lock)
    if not p then return end
    local mine, said = {}, {}
    for i, m in ipairs(p) do
      local x, y = {}, {}
      for j, q in ipairs(m) do
        local a, b = l[q[1]].who, l[q[2]].who
        -- \1 = me on my own screen, C# puts the word in the player's language there
        x[j] = (a.me and '\1' or a.name) .. ' ↔ ' .. (b.me and '\1' or b.name)
        y[j] = (a.me and myName() or a.name) .. ' ↔ ' .. (b.me and myName() or b.name)
      end
      local no = #p > 1 and i .. '. ' or ''
      mine[i], said[i] = no .. table.concat(x, '\n' .. (no ~= '' and '    ' or '')), no .. table.concat(y, ' / ')
    end
    G.text = #p == 0 and '\2' or table.concat(mine, '\n') -- \2 = done
    cur = { path = p, cols = cols, lock = lock, key = key(cols), text = table.concat(said, ' | ') }
  end

  -- fx = marks from C#: uid|name|belong|from|model|offsetX|x|y|z joined with ';'
  -- where: 0 = no chat, 1 = local, 2 = party, 3 = both
  function G.wilda(fx, where)
    G.err = nil
    if fx ~= '' then refresh() end
    local ok, e = pcall(read, fx)
    if not ok then G.err = C(e) end
    if where > 0 then
      ok, e = pcall(talk, shown ~= '' and (cur or {}) or nil, where)
      if not ok then G.err = C(e) end
    end
    rawset(_G, '__gg_out', (G.text or '') .. '\t' .. S(G.err or '') .. '\t' .. S(G.sent or ''))
    G.sent = nil
  end
  function G.wildaReset()
    shown, cur, G.text = '', nil, ''
    chat = { sent = 0, last = chat.last, expect = {} }
  end
end

---------------------------------------------------------------- Nabo
-- Hidden footprints (scene object 5040, 10 on one of three paths). Party leader = the party's own numbered scene marks (server),
-- otherwise the same effect on my screen only. The marks go away once the footprints are gone.
do
  local FOOT = 5040
  local ROUTE = {
    { 106146, 106158, 106159, 106160, 106161, 106162, 106163, 106164, 106165, 106166 },
    { 102969, 102970, 102973, 102980, 102981, 102982, 102983, 102984, 106179, 106180 },
    { 106184, 106196, 106197, 106198, 106199, 106200, 106201, 106202, 106203, 106204 },
  }
  local at, ping = nil, { sent = 0 }
  -- where the footprints of this map are (about 160 rows, read once when the dungeon is entered)
  local function load()
    at = {}
    for _, r in pairs(Z.TableMgr.GetTable('SceneObjectEntityTableMgr').GetDatas()) do
      if N(get(r, 'Id')) == FOOT then
        local uid, p = N(get(r, 'UId')), xyz(get(r, 'Position'))
        if uid and p then at[uid] = p end
      end
    end
  end
  local types
  local function markTypes()
    if types then return types end
    local l = {}
    for _, r in pairs(Z.TableMgr.GetTable('SceneMarkTypeMgr').GetDatas()) do
      local id = N(get(r, 'Id'))
      local num = N(S(get(r, 'Icon')):match('num(%d+)%s*$')) or id
      if id then l[#l + 1] = { id = id, num = num == 0 and 10 or num, fx = S(get(r, 'SceneEffectPath')) } end
    end
    table.sort(l, function(a, b) return a.num < b.num end)
    types = l
    return l
  end
  local function leader()
    local a, b
    pcall(function() a = Z.DataMgr.Get('team_data').TeamInfo.baseInfo.leaderId end)
    pcall(function() b = Z.ContainerMgr.CharSerialize.charBase.charId end)
    a = N(a) or 0
    return a ~= 0 and a == N(b), a ~= 0
  end
  local function onScreen(marks)
    -- the leader's marks are here already: leave them alone
    local ok, has = pcall(function() return Z.VMMgr.GetVM('scene_mark').HasSceneMark(marks[1].markType) end)
    if ok and has then G.how = 'theirs' return end
    for _, m in ipairs(marks) do Z.PlayerInputController:SetSceneMarkEffect(m.markType, m.fx, m.position.x, m.position.y, m.position.z, 0) end
    ping.mine, G.how = true, 'mine'
  end
  local function setMarks(marks)
    ping.marks, ping.mine, ping.party = marks, false, false
    if not leader() then return onScreen(marks) end
    local vm, cs, req = Z.VMMgr.GetVM('scene_mark'), Z.CancelSource.Rent(), {}
    for i, m in ipairs(marks) do req[i] = { markType = m.markType, position = m.position } end
    coro(function()
      local ok, r = pcall(function() return vm.AsyncSetSceneMarks(req, cs:CreateToken()) end)
      if ping.marks ~= marks then return end
      if ok and r then ping.party, G.how = true, 'party' else pcall(onScreen, marks) end
    end)
  end
  local function clearMarks()
    local marks, party, mine = ping.marks, ping.party, ping.mine
    ping.marks, ping.party, ping.mine, G.how = nil, nil, nil, nil
    if not marks then return end
    if mine then for _, m in ipairs(marks) do pcall(function() Z.PlayerInputController:RemoveSceneMarkEffect(m.markType) end) end end
    if not party then return end
    local vm, cs = Z.VMMgr.GetVM('scene_mark'), Z.CancelSource.Rent()
    coro(function()
      for _, m in ipairs(marks) do
        local ok, r = pcall(function()
          if vm.HasSceneMark(m.markType) then return vm.AsyncRemoveSceneMark(m.markType, cs:CreateToken()) end
          return true
        end)
        if not ok or r == false then return end
      end
    end)
  end
  local function tick()
    if not at then load() end
    local live, n = {}, 0
    for uid in pairs(at) do if byUuid(uid * 65536 + 3 * 64) then live[uid] = true; n = n + 1 end end
    if ping.marks then
      if n > 0 then ping.gone = nil else ping.gone = ping.gone or clock() end
      if ping.gone and clock() - ping.gone > 1000 then clearMarks(); ping.gone = nil end
      return
    end
    if n ~= ping.n then ping.n, ping.at = n, clock() end
    if n == 0 or ping.sent >= 5 then return end
    local isLeader, party = leader()
    -- in somebody else's party: give the leader's marks a moment to arrive first
    if party and not isLeader and clock() - ping.at < 2000 then return end
    local uids
    for _, r in ipairs(ROUTE) do
      local c = 0
      for _, u in ipairs(r) do if live[u] then c = c + 1 end end
      if c == n then uids = r end
    end
    if not uids then
      -- not one of the known paths: wait until the number stops growing, then in uid order
      if clock() - ping.at < 1000 then return end
      uids = {}
      for u in pairs(live) do uids[#uids + 1] = u end
      table.sort(uids)
    end
    ping.sent = ping.sent + 1
    local marks, t = {}, markTypes()
    for i, u in ipairs(uids) do
      local p = at[u]
      if t[i] and p then marks[#marks + 1] = { markType = t[i].id, fx = t[i].fx, position = { x = p[1], y = p[2], z = p[3], dir = 0 } } end
    end
    if #marks > 0 then setMarks(marks) end
  end
  function G.nabo()
    local ok, e = pcall(tick)
    rawset(_G, '__gg_out', S(G.how or '') .. '\t' .. (ok and '' or C(e)))
  end
  function G.naboReset()
    pcall(clearMarks)
    at, ping = nil, { sent = 0 }
  end
end
