-- D.A.R.K.S.T.A.R. chat bridge - server hook.
--
-- Copy to <Saved Games folder of the DCS SERVER>\Scripts\Hooks\ and restart the server. Nothing
-- has to be installed on any player's PC. A copy on a client does nothing: everything below only
-- runs where DCS.isServer() is true.
--
-- A player addresses the bot in the chat, starting with a marker and one of the bot's callsigns:
--
--     @Overlord picture
--     >> Overlord: bogey dope
--     » Overlord: Picture          (what the radio wheel sends)
--
-- The hook hides such a message from everybody else and files it for Darkstar, which answers over
-- the radio exactly as it answers an F10 menu click. The sender still sees their own line: DCS
-- shows a player's own chat locally before the server is asked, and no hook can take it back
-- (measured in the chat test of November 2026). That is why the line is meant to be readable.
--
-- Which callsigns count is decided by Darkstar, not here: while the bot runs it rewrites
-- <Saved Games>\Darkstar\ChatBridge\callsigns.txt every few seconds. A missing or stale file means
-- the bot is not running, and then this hook lets every message through untouched - swallowing a
-- request nobody is going to answer would be worse than showing it.
--
-- Request files: <Saved Games>\Darkstar\ChatBridge\In\*.txt, written as .tmp and renamed, so
-- Darkstar never reads half a file. Format: first line "darkstar-chat 1", then key=value lines.
--
-- Radio wheels: a player whose request came from the wheel (it starts with "»") is sent one chat
-- line - to them only, and again only when it changes - saying what their wheel should grey out:
--
--     » Overlord wheel: tactical on, airfield off, threat circle off, ground targets off
--
-- Darkstar writes what it answers into wheel.txt beside callsigns.txt; the player's client hook
-- (Darkstar-Wheel.lua) hands the line to the wheel. A player who never used the wheel gets nothing.

local lfs = require('lfs')

local root = lfs.writedir() .. 'Darkstar'                    -- '\\' is required: Lua 5.1 turns '\D' into 'D'
local base = root .. '\\ChatBridge'
local inDir = base .. '\\In'
local callsignFile = base .. '\\callsigns.txt'
local wheelFile = base .. '\\wheel.txt'

local STALE_AFTER = 60      -- seconds without a heartbeat before the bot counts as not running
local RECHECK_EVERY = 5     -- seconds between two looks at callsigns.txt

-- '\194\187' is "»" in UTF-8, spelled as bytes so the file's own encoding cannot break it.
local MARKERS = { '\194\187', '>>', '@' }

local WHEEL_EVERY = 1       -- seconds between two looks at wheel.txt while somebody uses a wheel

local callsigns = {}
local checkedAt = -RECHECK_EVERY
local filed = 0

-- Players whose requests came from a radio wheel: id -> { callsign = ..., sent = last line sent }.
local wheelUsers = {}
local wheelAt = -WHEEL_EVERY

local function note(text)
  pcall(function() log.write('DARKSTAR-CHAT', log.INFO, text) end)
end

local function trim(s)
  return (s:gsub('^%s+', ''):gsub('%s+$', ''))
end

local function oneLine(value)
  return (tostring(value or ''):gsub('[\r\n]', ' '))
end

-- Reads callsigns.txt again when it is due, and forgets every callsign once the heartbeat stops.
local function refresh()
  local now = os.time()
  if now - checkedAt < RECHECK_EVERY then return end
  checkedAt = now

  local modified = lfs.attributes(callsignFile, 'modification')
  if not modified or now - modified > STALE_AFTER then
    callsigns = {}
    return
  end

  local h = io.open(callsignFile, 'r')
  if not h then
    callsigns = {}
    return
  end

  local list = {}
  for line in h:lines() do
    line = trim(line)
    if line ~= '' and line:sub(1, 1) ~= '#' then list[#list + 1] = line end
  end
  h:close()

  -- Longest first, so "Overlord Two" is tried before "Overlord".
  table.sort(list, function(a, b) return #a > #b end)
  callsigns = list
end

-- "@Overlord picture" -> "Overlord", "picture". Nil when the message is not for the bot.
local function addressed(msg)
  local rest
  for _, marker in ipairs(MARKERS) do
    if msg:sub(1, #marker) == marker then
      rest = msg:sub(#marker + 1)
      break
    end
  end
  if not rest then return nil end

  rest = (rest:gsub('^%s+', ''))
  local lower = rest:lower()

  for _, callsign in ipairs(callsigns) do
    local wanted = callsign:lower()
    if lower:sub(1, #wanted) == wanted then
      local after = rest:sub(#wanted + 1)
      -- The callsign has to end where it ends: "@Overlordish" is not addressed to "Overlord".
      if after == '' or after:match('^[%s,:;%.!%-]') then
        return callsign, trim((after:gsub('^[%s,:;%.!%-]+', '')))
      end
    end
  end

  return nil
end

-- The player's group, which is what the bot locates them by. Empty for a spectator.
local function groupOf(slot)
  local unit = tonumber(tostring(slot or ''):match('^(%d+)'))
  if not unit then return '', '' end

  local name, id = '', ''
  pcall(function()
    name = DCS.getUnitProperty(unit, DCS.UNIT_GROUPNAME) or ''
    id = DCS.getUnitProperty(unit, DCS.UNIT_GROUP_MISSION_ID) or ''
  end)
  return tostring(name), tostring(id)
end

-- Writes one request. False when it could not, so the caller lets the message through instead.
local function file(id, callsign, text, to)
  local info = net.get_player_info(id) or {}
  local group, groupId = groupOf(info.slot)

  lfs.mkdir(root)
  lfs.mkdir(base)
  lfs.mkdir(inDir)

  filed = filed + 1
  local path = string.format('%s\\%010d-%05d', inDir, os.time(), filed % 100000)
  local h = io.open(path .. '.tmp', 'w')
  if not h then return false end

  h:write('darkstar-chat 1\n')
  h:write('player=', oneLine(info.name), '\n')
  h:write('ucid=', oneLine(info.ucid), '\n')
  h:write('side=', oneLine(info.side), '\n')
  h:write('group=', oneLine(group), '\n')
  h:write('groupid=', oneLine(groupId), '\n')
  h:write('callsign=', oneLine(callsign), '\n')
  h:write('to=', oneLine(to), '\n')
  h:write('text=', oneLine(text), '\n')
  h:close()

  return os.rename(path .. '.tmp', path .. '.txt') and true or false
end

-- What Darkstar answers, from wheel.txt: { tactical = bool, airfield = bool, targets = bool, circles = { [name] = true } }.
-- Nil when the file is missing or not in this format; a part that is missing counts as answered -
-- except the ground targets, which a bot that does not mention them does not know.
local function readWheelState()
  local h = io.open(wheelFile, 'r')
  if not h then return nil end

  local first = h:read('*l')
  if first ~= 'darkstar-wheel 1' then
    h:close()
    return nil
  end

  local state = { tactical = true, airfield = true, targets = false, circles = {} }
  for line in h:lines() do
    local key, value = line:match('^(%a+)=(.*)$')
    if key == 'tactical' then state.tactical = (value == '1')
    elseif key == 'airfield' then state.airfield = (value == '1')
    elseif key == 'targets' then state.targets = (value == '1')
    elseif key == 'circle' and value ~= '' then state.circles[value] = true end
  end
  h:close()
  return state
end

local function onOff(value) return value and 'on' or 'off' end

-- The line one player's wheel gets. With the bot not running, "offline": the wheel then says so
-- instead of greying anything out.
local function wheelLine(callsign, name, state)
  if not state then return MARKERS[1] .. ' ' .. callsign .. ' wheel: offline' end
  return string.format('%s %s wheel: tactical %s, airfield %s, threat circle %s, ground targets %s', MARKERS[1], callsign,
    onOff(state.tactical), onOff(state.airfield), onOff(state.circles[name] == true), onOff(state.targets))
end

-- Sends every wheel user their line when it has changed. Once a second at most, and not at all
-- while nobody has used a wheel - which is every server that never sees one.
local function updateWheels()
  if next(wheelUsers) == nil then return end

  local now = os.time()
  if now - wheelAt < WHEEL_EVERY then return end
  wheelAt = now

  refresh()
  local state = nil
  if #callsigns > 0 then state = readWheelState() end

  local serverId = 1
  pcall(function() serverId = net.get_server_id() end)

  for id, user in pairs(wheelUsers) do
    local info = net.get_player_info(id)
    if not info then
      wheelUsers[id] = nil
    else
      local line = wheelLine(user.callsign, tostring(info.name or ''), state)
      if line ~= user.sent then
        local ok, err = pcall(net.send_chat_to, line, id, serverId)
        if ok then user.sent = line else note('could not tell player ' .. tostring(id) .. ' their wheel state: ' .. tostring(err)) end
      end
    end
  end
end

local cb = {}

function cb.onPlayerTrySendChat(id, msg, to)
  if type(msg) ~= 'string' then return end

  local okServer, isServer = pcall(DCS.isServer)
  if not okServer or not isServer then return end

  refresh()
  if #callsigns == 0 then return end

  local callsign, text = addressed(trim(msg))
  if not callsign then return end

  -- A wheel-state line typed by a player is neither a request nor anything the others' wheels
  -- should believe: hidden, and not filed.
  if text:lower():sub(1, 6) == 'wheel:' then return '' end

  local ok, written = pcall(file, id, callsign, text, to)
  if not ok or not written then
    note('could not file a request, letting it through: ' .. tostring(written))
    return
  end

  -- From the wheel: from now on this player is told what their wheel should grey out.
  if trim(msg):sub(1, #MARKERS[1]) == MARKERS[1] then
    local user = wheelUsers[id] or {}
    user.callsign = callsign
    wheelUsers[id] = user
    wheelAt = -WHEEL_EVERY
  end

  return ''   -- hidden from everybody else; the sender keeps their own line
end

function cb.onSimulationFrame()
  local okServer, isServer = pcall(DCS.isServer)
  if okServer and isServer then updateWheels() end
end

function cb.onPlayerDisconnect(id)
  wheelUsers[id] = nil
end

function cb.onSimulationStop()
  wheelUsers = {}
end

-- Tells the bot where DCS itself is installed: the taxi networks it reads live under
-- Mods\terrains in that folder, and a bot running as a Windows service cannot find it in the
-- registry. lfs.currentdir() is the folder DCS was started from. Written once, at load.
local function reportDcsFolder()
  local ok, folder = pcall(lfs.currentdir)
  if not ok or not folder or folder == '' then return end
  lfs.mkdir(root)
  lfs.mkdir(base)
  local target = base .. '\\dcs-folder.txt'
  local h = io.open(target .. '.tmp', 'w')
  if not h then return end
  h:write(folder)
  h:close()
  os.remove(target)
  os.rename(target .. '.tmp', target)
end

DCS.setUserCallbacks(cb)
pcall(reportDcsFolder)
note('loaded, request folder ' .. inDir)
