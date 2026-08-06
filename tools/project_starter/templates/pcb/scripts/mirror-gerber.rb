#!/usr/bin/env ruby
require_relative "pcb_common"

if ARGV.size < 3 || ARGV.size > 4
  warn "Usage: ruby scripts/mirror-gerber.rb outline.gko input.gbr output.gbr [axis]"
  warn "axis defaults to y, matching the old Carvera board-flip workflow."
  exit 1
end

outline_filename, input_filename, output_filename = ARGV
axis = (ARGV[3] || "y").downcase
raise "axis must be x or y" unless %w[x y].include?(axis)

min, max = PcbCommon.coordinate_range(outline_filename, axis)
center = (min + max) / 2.0
coordinate_axis = axis.upcase
offset_axis = axis == "x" ? "I" : "J"
coordinate_regex = /#{coordinate_axis}(-?\d+)/
offset_regex = /#{offset_axis}(-?\d+)/

puts "Gerber mirror #{input_filename} -> #{output_filename} around #{axis.upcase} center #{center.round}"

File.open(output_filename, "w") do |output|
  File.foreach(input_filename) do |line|
    stripped = line.lstrip
    if !stripped.start_with?("%") && !stripped.start_with?("G04")
      line = line.gsub(coordinate_regex) do
        value = Regexp.last_match(1).to_i
        mirrored = (2.0 * center - value).round
        "#{coordinate_axis}#{PcbCommon.format_units(mirrored)}"
      end
      line = line.gsub(offset_regex) do
        value = Regexp.last_match(1).to_i
        "#{offset_axis}#{PcbCommon.format_units(-value)}"
      end
      line = line.gsub(/G0?[23]/) do |code|
        code.end_with?("2") ? code.sub(/2\z/, "3") : code.sub(/3\z/, "2")
      end
    end
    output.print(line)
  end
end

