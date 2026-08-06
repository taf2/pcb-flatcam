#!/usr/bin/env ruby
require_relative "pcb_common"

if ARGV.size != 4
  warn "Usage: ruby scripts/prepare-gerber.rb input.gbr output.gbr x_offset_mm y_offset_mm"
  exit 1
end

input_filename, output_filename, x_offset_mm, y_offset_mm = ARGV
decimals = PcbCommon.gerber_decimals(input_filename)
x_offset = PcbCommon.mm_to_units(x_offset_mm, decimals)
y_offset = PcbCommon.mm_to_units(y_offset_mm, decimals)

puts "Gerber translate #{input_filename} -> #{output_filename} by X=#{x_offset_mm}mm Y=#{y_offset_mm}mm"

File.open(output_filename, "w") do |output|
  File.foreach(input_filename) do |line|
    if !line.start_with?("%") && line.match?(/[XY]-?\d+/)
      line = line.gsub(/X(-?\d+)/) { "X#{PcbCommon.format_units(Regexp.last_match(1).to_i + x_offset)}" }
      line = line.gsub(/Y(-?\d+)/) { "Y#{PcbCommon.format_units(Regexp.last_match(1).to_i + y_offset)}" }
    end
    output.print(line)
  end
end

