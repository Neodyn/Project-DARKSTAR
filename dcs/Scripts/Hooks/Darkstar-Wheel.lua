-- D.A.R.K.S.T.A.R. radio wheel - client hook.
--
-- Goes on the PLAYER's PC: copy to <Saved Games>\DCS\Scripts\Hooks\ (the folder of the DCS you fly
-- with) and restart DCS. It belongs with Darkstar.Wheel.exe, which writes one line per wheel pick
-- into %TEMP%\Darkstar-Wheel\Out\. This hook sends each line into the DCS chat, where the server
-- hook (Darkstar-ChatBridge.lua) hides it from everybody else and hands it to Darkstar.
--
-- The other way round, the server hook sends this player one chat line about what the wheel
-- should grey out ("» Overlord wheel: tactical on, airfield off, threat circle off, ground targets
-- off"). This hook writes what follows "wheel:" to %TEMP%\Darkstar-Wheel\State.txt for the wheel, and deletes the
-- file whenever a mission starts or ends: one server's answer must not grey out another's wheel.
--
-- Only while connected to a server as a client: in single player there is nobody to send it to, and
-- a player hosting the mission is the server - there the line would go to nobody either. Lines are
-- then dropped, not kept: a request picked an hour ago in the main menu must not go out when the
-- next mission starts.

local lfs = require('lfs')

-- TMP before TEMP: that is the order Windows (and Path.GetTempPath in the wheel) uses.
local tmp = os.getenv('TMP') or os.getenv('TEMP') or ''
local wheelDir = tmp .. '\\Darkstar-Wheel'           -- '\\' is required: Lua 5.1 turns '\D' into 'D'
local outDir = wheelDir .. '\\Out'
local stateFile = wheelDir .. '\\State.txt'

-- '\194\187' is "»" in UTF-8, spelled as bytes so the file's own encoding cannot break it.
local WHEEL_MARKER = '\194\187'

local MAX_AGE = 10       -- seconds; an older pick is dropped instead of sent
local POLL_EVERY = 0.2   -- seconds between two looks at the folder

local nextPoll = 0

local function note(text)
  pcall(function() log.write('DARKSTAR-WHEEL', log.INFO, text) end)
end

local function connectedAsClient()
  local okM, multiplayer = pcall(DCS.isMultiplayer)
  local okS, server = pcall(DCS.isServer)
  return okM and okS and multiplayer == true and server == false
end

local function readLine(path)
  local h = io.open(path, 'r')
  if not h then return nil end
  local line = h:read('*l')
  h:close()
  return line
end

local cb = {}

function cb.onSimulationFrame()
  local now = os.clock()
  if now < nextPoll then return end
  nextPoll = now + POLL_EVERY

  if not lfs.attributes(outDir) then return end

  local files = {}
  for f in lfs.dir(outDir) do
    if f:sub(-4) == '.txt' then files[#files + 1] = f end
  end
  if #files == 0 then return end
  table.sort(files)   -- the wheel names its files by time, so this is the order they were picked in

  local client = connectedAsClient()
  local wallClock = os.time()

  for _, f in ipairs(files) do
    local path = outDir .. '\\' .. f
    local modified = lfs.attributes(path, 'modification') or 0
    local line = readLine(path)
    os.remove(path)

    if not client then
      note('not connected to a server as a client - dropped ' .. f)
    elseif wallClock - modified > MAX_AGE then
      note('older than ' .. MAX_AGE .. ' s - dropped ' .. f)
    elseif line and #line > 0 then
      local ok, err = pcall(net.send_chat, line, false)
      if not ok then note('could not send ' .. f .. ': ' .. tostring(err)) end
    end
  end
end

-- The server's line for this player's wheel. Only from the server itself: a player could type the
-- same words, and the server hook hides those anyway - this is the second lock on the same door.
function cb.onChatMessage(message, from)
  if type(message) ~= 'string' or message:sub(1, #WHEEL_MARKER) ~= WHEEL_MARKER then return end

  local okId, serverId = pcall(net.get_server_id)
  if okId and serverId ~= nil and from ~= nil and from ~= serverId then return end

  local state = message:match(' wheel:%s*(.-)%s*$')
  if not state or state == '' then return end

  pcall(function()
    lfs.mkdir(wheelDir)
    local h = io.open(stateFile .. '.tmp', 'w')
    if not h then return end
    h:write('wheel: ', state, '\n')
    h:close()
    os.remove(stateFile)   -- rename does not replace a file on Windows
    os.rename(stateFile .. '.tmp', stateFile)
  end)
end

local function forgetState()
  pcall(os.remove, stateFile)
end

function cb.onMissionLoadBegin() forgetState() end
function cb.onSimulationStop() forgetState() end
function cb.onNetDisconnect() forgetState() end

DCS.setUserCallbacks(cb)
note('loaded, watching ' .. outDir)
