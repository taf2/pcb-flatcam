#!/usr/bin/env ruby
require_relative "pcb_common"

if ARGV.size < 3 || ARGV.size > 4
  warn "Usage: ruby scripts/mirror-drill.rb outline.gko input.drl output.drl [axis]"
  warn "axis defaults to y, matching the old Carvera board-flip workflow."
  exit 1
end

outline_filename, input_filename, output_filename = ARGV
axis = (ARGV[3] || "y").downcase
raise "axis must be x or y" unless %w[x y].include?(axis)

gerber_decimals = PcbCommon.gerber_decimals(outline_filename)
drill_decimals = PcbCommon.drill_decimals(input_filename)
min, max = PcbCommon.coordinate_range(outline_filename, axis)
center_mm = ((min + max) / 2.0) / PcbCommon.scale(gerber_decimals)
center = center_mm * PcbCommon.scale(drill_decimals)
minimum_width = drill_decimals + 3
regex = /#{axis.upcase}(-?\d+(?:\.\d+)?)/

puts "Drill mirror #{input_filename} -> #{output_filename} around #{axis.upcase} center #{center_mm.round(4)}mm"

File.open(output_filename, "w") do |output|
  File.foreach(input_filename) do |line|
    if !line.start_with?(";") && line.match?(regex)
      line = line.gsub(regex) do
        value = Regexp.last_match(1)
        mirrored = value.include?(".") ? format("%.#{[value.split(".")[1].length, drill_decimals, gerber_decimals].max}f", 2.0 * center_mm - value.to_f) : PcbCommon.format_units((2.0 * center - value.to_i).round, minimum_width: minimum_width)
        axis.upcase + mirrored
      end
    end
    output.print(line)
  end
end

