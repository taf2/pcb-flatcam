#!/usr/bin/env ruby
require_relative "pcb_common"

if ARGV.size != 3
  warn "Usage: ruby scripts/center-compute.rb gerber/Gerber_BoardOutlineLayer.GKO stock_width_mm stock_height_mm"
  exit 1
end

outline, stock_width_mm, stock_height_mm = ARGV
decimals = PcbCommon.gerber_decimals(outline)
scale = PcbCommon.scale(decimals).to_f
min_x, max_x, min_y, max_y = PcbCommon.board_bounds(outline)

pcb_width_mm = (max_x - min_x) / scale
pcb_height_mm = (max_y - min_y) / scale
x_offset_mm = (Float(stock_width_mm) - pcb_width_mm) / 2.0 - (min_x / scale)
y_offset_mm = (Float(stock_height_mm) - pcb_height_mm) / 2.0 - (min_y / scale)

puts "Board outline: #{pcb_width_mm.round(3)} mm x #{pcb_height_mm.round(3)} mm"
puts "Stock: #{Float(stock_width_mm).round(3)} mm x #{Float(stock_height_mm).round(3)} mm"
puts "Translate X by: #{x_offset_mm.round(4)} mm"
puts "Translate Y by: #{y_offset_mm.round(4)} mm"
puts
puts "Cygwin:"
puts "  sh scripts/prepare-position.sh #{x_offset_mm.round(4)} #{y_offset_mm.round(4)}"
puts "PowerShell fallback:"
puts "  .\\scripts\\prepare-position.ps1 -X #{x_offset_mm.round(4)} -Y #{y_offset_mm.round(4)}"

