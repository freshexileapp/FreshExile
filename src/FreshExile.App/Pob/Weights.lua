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

function FX_Weights(xml)
	__mainObject__.main:SetMode("BUILD", false, "FreshExile", xml)
	runCallback("OnFrame")
	local build = __mainObject__.main.modes["BUILD"]
	-- PoB swallows a failure while loading a section; a build without its tree would give numbers that only look right
	if __mainObject__.main.mode ~= "BUILD" or not build.treeTab.specList[1] then
		error("PoB did not load the build (tree missing)")
	end
	build.calcsTab:BuildOutput()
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
	return table.concat(out, "|")
end
