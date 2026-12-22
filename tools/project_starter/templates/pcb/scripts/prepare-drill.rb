#!/usr/bin/env ruby
require_relative "pcb_common"

if ARGV.size != 4
  warn "Usage: ruby scripts/prepare-drill.rb input.drl output.drl x_offset_mm y_offset_mm"
  exit 1
end

input_filename, output_filename, x_offset_mm, y_offset_mm = ARGV
decimals = PcbCommon.drill_decimals(input_filename)
x_offset = PcbCommon.mm_to_units(x_offset_mm, decimals)
y_offset = PcbCommon.mm_to_units(y_offset_mm, decimals)
minimum_width = decimals + 3
translate = ->(value, offset) { value.include?(".") ? format("%.#{[value.split(".")[1].length, decimals].max}f", value.to_f + offset.to_f / (10**decimals)) : PcbCommon.format_units(value.to_i + offset, minimum_width: minimum_width) }

puts "Drill translate #{input_filename} -> #{output_filename} by X=#{x_offset_mm}mm Y=#{y_offset_mm}mm"

File.open(output_filename, "w") do |output|
  File.foreach(input_filename) do |line|
    if line.match?(/[XY]-?\d+/) && !line.start_with?(";")
      line = line.gsub(/X(-?\d+(?:\.\d+)?)/) do
        "X#{translate.call(Regexp.last_match(1), x_offset)}"
      end
      line = line.gsub(/Y(-?\d+(?:\.\d+)?)/) do
        "Y#{translate.call(Regexp.last_match(1), y_offset)}"
      end
    end
    output.print(line)
  end
end

