-- AUTO HELPER MODE FILES: how they work (written for whoever, or whatever AI, writes the next one)
--
-- One file = one class mode. Put it in  plugindata\stellar.toolkit.data\auto_modes\<id>.lua  (id: letters, digits, _ and -).
-- It shows up in the list "직업 모드" of the auto helper within a second, no game restart, and is read again whenever it
-- changes. A file there replaces the built-in one of the same id. Built-in files: core_src\auto_modes\*.lua (nanmu.lua is
-- the example to copy). Text is UTF-8. Comments in English.
--
-- The file runs once and must set one table:
--   rawset(_G, '__auto_mode', {
--     name  = { '난무 모드', 'Skyward mode', '乱風モード' },       -- ko, en, ja; en and ja may be left out
--     help  = { { 'ko line', 'en line', 'ja line' }, ... },         -- up to 5 lines behind the "?" button
--     needs = { 1419, 1424 },                                       -- the mode runs only while all these skills are in slots 1-9
--     res   = { cour = 14011, sharp = 14001 },                      -- resources to read: my name = resource id
--     watch = { 'sharp' },                                          -- of these, every change is written to the log
--     buffs = { 2205161, 2205211 },                                 -- buff base ids to pass on
--     words = { ['공중 반격'] = { 'Skyfall', '飛燕乱' } },           -- translations of the labels step() returns (en, ja)
--     switches = {                                                  -- toggles drawn under the mode, 12 at most, in this order
--       { key = 'follow', on = true, name = { ko, en, ja }, help = { ... },
--         air = { 1419 },                  -- optional: these skills are played in their air form on the ground too
--         stop = { { 141901, 3 } } },      -- optional: stage group 141901 may not go on to stage 3, the skill ends instead
--     },                                   -- a switch without air/stop does nothing by itself: read it in step() as s.on.key
--     step = function(s) ... return slot, skill, label, log end,
--   })
--
-- step(s) is called every frame while auto battle runs at a target. It only decides; the toolkit presses.
--   s.now    ms, only for differences         s.skill  id of the running skill (1401.. = normals of Wind Knight, 0 = none)
--   s.reset  true after any break: forget what was remembered
--   s.res    { cour = 13000, ... }            Courage 14011 is x100, -1 = could not be read
--   s.slots  [slot] = { id, cd, n, left }     slot 1 normal, 2-5 = keys 1-4, 9 = key 5, 6 ultimate, 7 and 8 imagines
--                                             cd true = not ready, n = charges, left = seconds. A slot's id changes with its skill.
--   s.buffs  [base id] = { n, left }          stacks and ms left; missing = not up. A new buff can show some 0.3 s late.
--   s.on     [switch key] = true / false
-- Returns: slot to press (0 = nothing), id of the skill expected there (another skill in the slot is not pressed), a short
-- label for the status line, and optional log lines. Returning the same skill every frame until it starts is right.
--
-- Rules for a file: no game calls (Z.*), nothing that waits, no long loops: it runs inside the game's frame. On an error the
-- mode presses nothing until the file changes; the reason is in auto_mode_log.txt next to this folder. That log also has
-- SKILL (what really ran), PRESS, NEXT (from the file), SLOTS (+ ready, - cooling), CUT (stop worked), AIR (air form worked
-- and the stage group seen: a skill's groups are its id and two more digits), COST (ms per look).
-- Auto battle of the game must be set to normals only. Holding a number key, WASD or space pauses the mode.
-- Needing anything else from the game (another hook, another value) is a change in PassionTrace\InputHelper.Modes.cs.
rawset(_G, '__am', rawget(_G, '__am') or {})

local function clean(v) return (tostring(v or ''):gsub('[\t\r\n]', ' ')) end

-- Runs a file and lays its table out as lines of tab separated fields for the toolkit.
rawset(_G, '__am_load', function(id, text)
  rawset(_G, '__am_out', '')
  rawset(_G, '__auto_mode', nil)
  local out = {}
  local function put(...)
    local t = { ... }
    for i = 1, select('#', ...) do t[i] = clean(t[i]) end
    out[#out + 1] = table.concat(t, '\t')
  end
  local function triple(t) if type(t) ~= 'table' then t = { t } end return t[1], t[2], t[3] end
  local function numbers(t) local r = {} for _, v in ipairs(t or {}) do r[#r + 1] = string.format('%d', v) end return table.concat(r, ',') end
  local ok, err = pcall(function()
    local f, why = (loadstring or load)(text, '=' .. id)
    if not f then error(why, 0) end
    f()
    local m = rawget(_G, '__auto_mode')
    if type(m) ~= 'table' or type(m.step) ~= 'function' then error('the file sets no __auto_mode with a step function', 0) end
    put('name', triple(m.name or id))
    for _, l in ipairs(m.help or {}) do put('help', triple(l)) end
    put('needs', numbers(m.needs))
    put('buffs', numbers(m.buffs))
    for k, v in pairs(m.res or {}) do put('res', k, string.format('%d', v)) end
    for _, k in ipairs(m.watch or {}) do put('watch', k) end
    for k, v in pairs(m.words or {}) do put('word', k, v[1], v[2]) end
    for _, w in ipairs(m.switches or {}) do
      local stop = {}
      for _, p in ipairs(w.stop or {}) do stop[#stop + 1] = string.format('%d:%d', p[1], p[2]) end
      put('switch', w.key, w.on and 1 or 0, numbers(w.air), table.concat(stop, ','), triple(w.name or w.key))
      for _, l in ipairs(w.help or {}) do put('about', triple(l)) end
    end
    rawget(_G, '__am')[id] = m.step
  end)
  rawset(_G, '__auto_mode', nil)
  rawset(_G, '__am_out', ok and table.concat(out, '\n') or ('ERROR ' .. tostring(err)))
end)

rawset(_G, '__am_step', function(id, s)
  rawset(_G, '__am_out', '')
  local ok, slot, skill, label, log = pcall(rawget(_G, '__am')[id], s)
  if not ok then rawset(_G, '__am_out', 'ERROR ' .. tostring(slot)) return end
  rawset(_G, '__am_out', string.format('%d;%d;', tonumber(slot) or 0, tonumber(skill) or 0) .. (tostring(label or ''):gsub(';', ',')) .. ';' .. tostring(log or ''))
end)
