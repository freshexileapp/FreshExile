-- FreshExile's side of PoB: start PoB headless (like PoB's own HeadlessWrapper.lua), then FX_Weights(xml) loads a
-- build and answers how much DPS and EHP the build keeps without each worn item. Runs in the PoB folder (the working
-- directory): PoB finds its Modules/, Classes/, Data/ by relative paths.

package.path = "lua/?.lua;lua/?/init.lua;" .. package.path
package.cpath = "?.dll;" .. package.cpath

-- PoB talks a lot while loading; the worker's stdout carries only the answers
print = function() end
arg = { }

function GetVirtualScreenSize() return 1920, 1080 end
__callbackTable__ = { }
function runCallback(name, ...)
	if __callbackTable__[name] then
		return __callbackTable__[name](...)
	elseif __mainObject__ and __mainObject__[name] then
		return __mainObject__[name](__mainObject__, ...)
	end
end
local l_require = require
function require(name)
	-- no web requests from here: PoB's update check and build downloads are not used
	if name == "lcurl.safe" then return end
	return l_require(name)
end

-- PoB's runtime inflates its compressed data (the timeless jewels' tables, build codes) with zlib; the headless stubs
-- return "" there, which leaves a build with a timeless jewel without its tree. zlib1.dll ships with PoB.
do
	local ffi = require("ffi")
	ffi.cdef[[
		typedef struct fx_z_stream {
			const unsigned char *next_in; unsigned int avail_in; unsigned long total_in;
			unsigned char *next_out; unsigned int avail_out; unsigned long total_out;
			const char *msg; void *state; void *zalloc; void *zfree; void *opaque;
			int data_type; unsigned long adler; unsigned long reserved;
		} fx_z_stream;
		const char *zlibVersion(void);
		int inflateInit2_(fx_z_stream *strm, int windowBits, const char *version, int stream_size);
		int inflate(fx_z_stream *strm, int flush);
		int inflateEnd(fx_z_stream *strm);
		int deflateInit2_(fx_z_stream *strm, int level, int method, int windowBits, int memLevel, int strategy, const char *version, int stream_size);
		int deflate(fx_z_stream *strm, int flush);
		int deflateEnd(fx_z_stream *strm);
	]]
	local z = ffi.load("zlib1.dll")
	local CHUNK = 262144
	local buf = ffi.new("unsigned char[?]", CHUNK)

	local function pump(strm, step, finish)
		local parts = { }
		repeat
			strm.next_out = buf
			strm.avail_out = CHUNK
			local rc = step(strm, finish)
			parts[#parts + 1] = ffi.string(buf, CHUNK - strm.avail_out)
			if rc == 1 then return table.concat(parts) end -- Z_STREAM_END
			if rc ~= 0 and not (rc == -5 and strm.avail_out ~= 0) then return nil end
		until strm.avail_in == 0 and strm.avail_out ~= 0
		return table.concat(parts)
	end

	local function inflate(data, windowBits)
		local strm = ffi.new("fx_z_stream")
		if z.inflateInit2_(strm, windowBits, z.zlibVersion(), ffi.sizeof(strm)) ~= 0 then return nil end
		strm.next_in = data
		strm.avail_in = #data
		local out = pump(strm, z.inflate, 0)
		z.inflateEnd(strm)
		return out
	end

	function Inflate(data)
		if not data or #data == 0 then return "" end
		-- zlib or gzip header (15 + 32 detects either), else a raw deflate stream
		return inflate(data, 47) or inflate(data, -15) or ""
	end

	function Deflate(data, isGzip)
		local strm = ffi.new("fx_z_stream")
		if z.deflateInit2_(strm, 9, 8, isGzip and 31 or 15, 8, 0, z.zlibVersion(), ffi.sizeof(strm)) ~= 0 then return "" end
		strm.next_in = data
		strm.avail_in = #data
		local out = pump(strm, z.deflate, 4) -- Z_FINISH
		z.deflateEnd(strm)
		return out or ""
	end
end

dofile("Launch.lua")
runCallback("OnInit")
runCallback("OnFrame")
if __mainObject__.promptMsg then
	error(tostring(__mainObject__.promptMsg))
end

local function dps(o)
	if o.FullDPS and o.FullDPS > 0 then return o.FullDPS end
	return o.CombinedDPS or o.TotalDPS or 0
end

local function num(x) return string.format("%.6g", x or 0) end

-- the build last loaded: the price check asks about one build many times in a row, loading it takes a while
local loadedXml

local function load(xml)
	if xml == loadedXml and __mainObject__.main.mode == "BUILD" then return __mainObject__.main.modes["BUILD"] end
	loadedXml = nil
	__mainObject__.main:SetMode("BUILD", false, "FreshExile", xml)
	runCallback("OnFrame")
	local build = __mainObject__.main.modes["BUILD"]
	-- PoB swallows a failure while loading a section; a build without its tree would give numbers that only look right
	if __mainObject__.main.mode ~= "BUILD" or not build.treeTab.specList[1] then
		error("PoB did not load the build (tree missing)")
	end
	build.calcsTab:BuildOutput()
	loadedXml = xml
	return build
end

function FX_Weights(xml)
	local build = load(xml)
	local calc, base = build.calcsTab:GetMiscCalculator()
	local out = { "base\t" .. num(dps(base)) .. "\t" .. num(base.TotalEHP) }
	for _, slot in ipairs(build.itemsTab.orderedSlots) do
		local item = build.itemsTab.items[slot.selItemId]
		-- a jewel counts only in a socket the tree takes; the swap set is not worn
		local worn = item and not slot.slotName:match("Swap")
			and (not slot.nodeId or build.spec.allocNodes[slot.nodeId])
		if worn then
			local o = calc({ repSlotName = slot.slotName, repItem = nil })
			out[#out + 1] = slot.slotName .. "\t" .. (slot.nodeId or 0) .. "\t" .. num(dps(o)) .. "\t" .. num(o.TotalEHP)
		end
	end
	-- the Animate Guardian's gear: the set its gem dresses it from, each item taken off it in turn ("G:Helmet")
	local guardian = { }
	for _, group in ipairs(build.skillsTab.socketGroupList) do
		for _, gem in ipairs(group.gemList or { }) do
			local id = gem.skillMinionItemSet
			if id and gem.nameSpec and gem.nameSpec:match("^Animate Guardian") and id ~= build.itemsTab.activeItemSetId then
				guardian[id] = build.itemsTab.itemSets[id]
			end
		end
	end
	for _, set in pairs(guardian) do
		for _, slot in ipairs(build.itemsTab.orderedSlots) do
			local s = not slot.nodeId and not slot.slotName:match("Swap") and set[slot.slotName]
			if s and s.selItemId and s.selItemId ~= 0 and build.itemsTab.items[s.selItemId] then
				local keep = s.selItemId
				s.selItemId = 0
				local ok, o = pcall(calc, { })
				s.selItemId = keep
				if ok and o then
					out[#out + 1] = "G:" .. slot.slotName .. "\t0\t" .. num(dps(o)) .. "\t" .. num(o.TotalEHP)
				end
			end
		end
	end
	return table.concat(out, "|")
end

-- ---- the price check: an offer put into the build in place of what it would replace ----

local dkjson = require("dkjson")

-- the trade's influence keys → the line PoB reads ("Searing Exarch Item")
local influences = {
	{ "shaper", "Shaper" }, { "elder", "Elder" }, { "crusader", "Crusader" }, { "redeemer", "Redeemer" },
	{ "hunter", "Hunter" }, { "warlord", "Warlord" }, { "searing", "Searing Exarch" }, { "tangled", "Eater of Worlds" },
}
local rarities = { [0] = "Normal", [1] = "Magic", [2] = "Rare", [3] = "Unique", [9] = "Unique" }

-- the fetch's "item" object as PoB's own item text, the way PoB's trade tab writes it (TradeQueryRequests.lua); a mod
-- line comes as a plain string or, on the newer answer, as an object with its description and flags
local function itemText(item)
	local lines = { }
	local function add(s) lines[#lines + 1] = s end
	local function line(m, tag)
		if type(m) == "table" then
			local s = ""
			for flag, on in pairs(m.flags or { }) do
				if on == true then s = s .. "{" .. flag .. "}" end
			end
			if m.domain == "crafted" and not s:find("{crafted}", 1, true) then s = s .. "{crafted}" end
			if m.domain == "fractured" and not s:find("{fractured}", 1, true) then s = s .. "{fractured}" end
			return (tag or "") .. s .. escapeGGGString(m.description or m.text or "")
		end
		return (tag or "") .. escapeGGGString(tostring(m))
	end
	add("Rarity: " .. (item.rarity or rarities[item.frameType] or "Rare"))
	if item.name and item.name ~= "" then add(escapeGGGString(item.name)) end
	add(escapeGGGString(item.typeLine or item.baseType or ""))
	-- PoB must read every property line, or what follows is taken for mod lines: it does read the site's
	for _, p in ipairs(item.properties or { }) do
		local name = escapeGGGString(p.name or "")
		if p.values and p.values[1] then add(name .. ": " .. tostring(p.values[1][1])) else add(name) end
	end
	if item.ilvl then add("Item Level: " .. item.ilvl) end
	if item.sockets then
		local colours = { }
		for _, s in ipairs(item.sockets) do colours[#colours + 1] = s.sColour end
		add("Sockets: " .. table.concat(colours, "-"))
	end
	local enchant, scourge, implicit = item.enchantMods or { }, item.scourgeMods or { }, item.implicitMods or { }
	add("Implicits: " .. (#enchant + #scourge + #implicit))
	for _, m in ipairs(enchant) do add(line(m, "{enchant}")) end
	for _, m in ipairs(scourge) do add(line(m, "{scourge}")) end
	for _, m in ipairs(implicit) do add(line(m)) end
	for _, m in ipairs(item.fracturedMods or { }) do add(line(m, "{fractured}")) end
	for _, m in ipairs(item.explicitMods or { }) do add(line(m)) end
	for _, m in ipairs(item.craftedMods or { }) do add(line(m, "{crafted}")) end
	for _, inf in ipairs(influences) do
		if (item.influences and item.influences[inf[1]]) or item[inf[1]] == true then add(inf[2] .. " Item") end
	end
	if item.fractured then add("Fractured Item") end
	if item.synthesised then add("Synthesised Item") end
	if item.duplicated then add("Mirrored") end
	if item.corrupted then add("Corrupted") end
	return table.concat(lines, "\n")
end

-- the slots an item could take in the build: rings and jewels try each place (the one that gains most is kept),
-- a unique already worn only its own; a flask only the place of the same flask
local function places(build, item)
	local tab = build.itemsTab
	local base = item.base
	if not base then return { } end
	local function worn(name)
		local slot = tab.slots[name]
		return slot and tab.items[slot.selItemId]
	end
	local function same(w) return w and w.rarity == "UNIQUE" and item.rarity == "UNIQUE" and w.title == item.title end
	local function valid(name) return tab.slots[name] and tab:IsItemValidForSlot(item, name) end
	local t = base.type
	local out = { }
	if t == "Ring" then
		for _, n in ipairs({ "Ring 1", "Ring 2" }) do if same(worn(n)) then return { n } end end
		for _, n in ipairs({ "Ring 1", "Ring 2" }) do if valid(n) then out[#out + 1] = n end end
	elseif t == "Jewel" then
		-- an empty socket or a rare / magic jewel's; a unique's only when there is no other (PoB does not count what
		-- a Stormshroud or a Watcher's Eye is kept for as fully as their damage)
		local uniques = { }
		for nodeId, slot in pairs(tab.sockets) do
			if build.spec.allocNodes[nodeId] then
				local w = tab.items[slot.selItemId]
				if same(w) then return { slot.slotName } end
				-- a cluster's socket keeps its cluster: the tree behind it would go with it
				if not (w and w.clusterJewel) and tab:IsItemValidForSlot(item, slot.slotName) then
					local list = (w and w.rarity == "UNIQUE") and uniques or out
					list[#list + 1] = slot.slotName
				end
			end
		end
		if #out == 0 then out = uniques end
	elseif t == "Flask" or t == "Tincture" then
		for i = 1, 5 do if same(worn("Flask " .. i)) then return { "Flask " .. i } end end
		for i = 1, 5 do
			local w = worn("Flask " .. i)
			if w and w.base and (w.baseName == item.baseName or (t == "Tincture" and w.base.type == "Tincture")) then return { "Flask " .. i } end
		end
	elseif t == "Shield" or t == "Quiver" then
		if valid("Weapon 2") then out[1] = "Weapon 2" end
	elseif base.weapon then
		if valid("Weapon 1") then out[1] = "Weapon 1" end
		-- a second one-handed weapon held in the off hand
		local off = worn("Weapon 2")
		if off and off.base and off.base.weapon and valid("Weapon 2") then out[#out + 1] = "Weapon 2" end
	elseif valid(t) then
		out[1] = t
	end
	return out
end

-- FX_Swap("xml␞T:item text␞J:item json␞…"): the build's DPS and EHP, then for each item the place where it gains most
-- and the build's DPS and EHP with it there ("-" for an item with no place in this build)
function FX_Swap(packet)
	local parts = { }
	for p in (packet .. "\30"):gmatch("(.-)\30") do parts[#parts + 1] = p end
	local build = load(parts[1])
	local calc, base = build.calcsTab:GetMiscCalculator()
	local bd, be = dps(base), base.TotalEHP or 0
	local out = { "base\t" .. num(bd) .. "\t" .. num(be) }
	for i = 2, #parts do
		local kind, body = parts[i]:sub(1, 2), parts[i]:sub(3)
		local answer = "-"
		local ok, err = pcall(function()
			local raw = kind == "J:" and itemText(dkjson.decode(body)) or body
			local item = new("Item"):Item(raw)
			local best, bestScore
			for _, slot in ipairs(places(build, item)) do
				local o = calc({ repSlotName = slot, repItem = item })
				local d, e = dps(o), o.TotalEHP or 0
				local score = (bd > 0 and d / bd or 0) + (be > 0 and e / be or 0)
				if not bestScore or score > bestScore then
					bestScore = score
					best = slot .. "\t" .. num(d) .. "\t" .. num(e)
				end
			end
			if best then answer = best end
		end)
		out[#out + 1] = ok and answer or "-"
	end
	return table.concat(out, "|")
end

-- ---- the character against the stage: the stage's tree and gems in the character's gear ----

-- FX_Gap("stage xml␞slot⇥item text␞J<x>⇥jewel text␞…"): the stage as written (goal), the same build in the character's
-- items and jewels (me), then for each of the stage's worn items and jewels "slot⇥where it went⇥dps⇥ehp": the
-- character's gear with that one item put in. A profile's jewel comes by its socket's position ("J3": the tree's fourth
-- jewel socket), answered "worn⇥J3⇥Jewel 26725" where it was put. A ring goes where it gains most (or where the
-- character wears the same unique), a flask or a unique jewel where the character's like is. Cluster jewels stay the
-- stage's on both sides: the tree behind them is the stage's
function FX_Gap(packet)
	local parts = { }
	for p in (packet .. "\30"):gmatch("(.-)\30") do parts[#parts + 1] = p end
	local build = load(parts[1])
	-- dressed in the character's items below: the next request loads the build afresh
	loadedXml = nil
	local tab = build.itemsTab
	local _, goal = build.calcsTab:GetMiscCalculator()
	-- the slots every profile shows (empty there = empty); the special slots only when the profile has them
	local always = { ["Weapon 1"] = true, ["Weapon 2"] = true, ["Helmet"] = true, ["Body Armour"] = true, ["Gloves"] = true,
		["Boots"] = true, ["Amulet"] = true, ["Ring 1"] = true, ["Ring 2"] = true, ["Belt"] = true,
		["Flask 1"] = true, ["Flask 2"] = true, ["Flask 3"] = true, ["Flask 4"] = true, ["Flask 5"] = true }
	local mine, jewels = { }, { }
	for i = 2, #parts do
		local name, text = parts[i]:match("^(.-)\t(.*)$")
		if name then
			local ok, item = pcall(function() return new("Item"):Item(text) end)
			if ok and item and item.base then
				tab:AddItem(item, true)
				local x = name:match("^J(%d+)$")
				if x then
					local node = build.latestTree.jewelSlots[tonumber(x) + 1]
					if node and not item.clusterJewel then jewels[#jewels + 1] = { key = name, node = node, item = item } end
				else
					mine[name] = item
				end
			end
		end
	end
	local function worn(slot) return not slot.nodeId and (always[slot.slotName] or mine[slot.slotName]) and tab.slots[slot.slotName] == slot end

	-- the stage's items and its jewels outside clusters, in the sockets its tree takes
	local target = { }
	for _, slot in ipairs(tab.orderedSlots) do
		local it = worn(slot) and tab.items[slot.selItemId]
		if it then target[#target + 1] = { slot.slotName, it } end
	end
	local sockets = { }
	for nodeId, slot in pairs(tab.sockets) do
		local it = tab.items[slot.selItemId]
		if build.spec.allocNodes[nodeId] and not (it and it.clusterJewel) then sockets[#sockets + 1] = nodeId end
	end
	table.sort(sockets)
	for _, nodeId in ipairs(sockets) do
		local slot = tab.sockets[nodeId]
		local it = tab.items[slot.selItemId]
		if it then target[#target + 1] = { slot.slotName, it } end
	end

	-- dressed: the character's items, then its jewels in their own sockets (or a free one the stage's tree takes)
	for _, slot in ipairs(tab.orderedSlots) do
		if worn(slot) then
			local it = mine[slot.slotName]
			slot:SetSelItemId(it and it.id or 0)
		end
	end
	for _, nodeId in ipairs(sockets) do tab.sockets[nodeId]:SetSelItemId(0) end
	local free = { }
	for _, nodeId in ipairs(sockets) do free[nodeId] = true end
	local wornLines, placed = { }, { }
	local function put(j, nodeId)
		free[nodeId] = nil
		tab.sockets[nodeId]:SetSelItemId(j.item.id)
		placed[nodeId] = j.item
		wornLines[#wornLines + 1] = "worn\t" .. j.key .. "\t" .. tab.sockets[nodeId].slotName
	end
	local later = { }
	for _, j in ipairs(jewels) do
		if free[j.node] then put(j, j.node) else later[#later + 1] = j end
	end
	for _, j in ipairs(later) do
		for _, nodeId in ipairs(sockets) do
			if free[nodeId] and tab:IsItemValidForSlot(j.item, tab.sockets[nodeId].slotName) then put(j, nodeId) break end
		end
	end

	-- the calculator's own base pass is cached by skill and would give the stage's numbers again: one without an override does not
	local calc = build.calcsTab:GetMiscCalculator()
	local me = calc({ })
	local md, mE = dps(me), me.TotalEHP or 0
	local out = { "goal\t" .. num(dps(goal)) .. "\t" .. num(goal.TotalEHP), "me\t" .. num(md) .. "\t" .. num(mE) }
	for _, l in ipairs(wornLines) do out[#out + 1] = l end
	local function same(a, b) return a and b and a.rarity == "UNIQUE" and b.rarity == "UNIQUE" and a.title == b.title end
	for _, t in ipairs(target) do
		local name, item = t[1], t[2]
		local cands = { name }
		if name == "Ring 1" or name == "Ring 2" then
			cands = { "Ring 1", "Ring 2" }
			for _, n in ipairs(cands) do if same(mine[n], item) then cands = { n } break end end
		elseif name:match("^Flask") then
			for i = 1, 5 do
				local m = mine["Flask " .. i]
				if same(m, item) or (m and item.rarity ~= "UNIQUE" and m.baseName == item.baseName) then cands = { "Flask " .. i } break end
			end
		elseif name:match("^Jewel") then
			-- the same unique jewel the character has elsewhere is that one, not the one in this socket
			for nodeId, it in pairs(placed) do
				if same(it, item) then cands = { tab.sockets[nodeId].slotName } break end
			end
		end
		local best, bestScore
		for _, to in ipairs(cands) do
			local ok, o = pcall(calc, { repSlotName = to, repItem = item })
			if ok and o then
				local d, e = dps(o), o.TotalEHP or 0
				local score = (md > 0 and d / md or 0) + (mE > 0 and e / mE or 0)
				if not bestScore or score > bestScore then
					bestScore = score
					best = name .. "\t" .. to .. "\t" .. num(d) .. "\t" .. num(e)
				end
			end
		end
		if best then out[#out + 1] = best end
	end
	return table.concat(out, "|")
end
