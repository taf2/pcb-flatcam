#!/usr/bin/env ruby

input_file = ARGV[0]
power_level = (ARGV[1] || "10").to_i
x_offset = (ARGV[2] || 0.0).to_f
y_offset = (ARGV[3] || 0.0).to_f
speed = (ARGV[4] || 120).to_i
output_file = ARGV[5] || input_file.sub(%r{(^|/)flatcam(/|$)|(^|\\)flatcam(\\|$)}) { |m| m.tr("\\", "/").sub("flatcam", "cut") }

if input_file.nil?
  warn "Usage: ruby scripts/post-laser-makera.rb flatcam/input.nc power x_offset y_offset speed [output.nc]"
  exit 1
end

output = []
capturing = false
started = false
ended = false

start_codes = [
  "G01 F3000",
  ";USER START SCRIPT",
  "M323",
  "M324",
  "M321",
  "G0 Z0",
  ";USER START SCRIPT",
  "",
  "G00 G17 G40 G21 G54",
  "G90",
  "M03",
  "M325 S0"
]

end_codes = [
  "M325 S0",
  "G0 Z15 F3000",
  "M322",
  "G28"
]

File.foreach(input_file) do |raw_line|
  line = raw_line.strip

  if !capturing
    if line.match?(/^M0?3\b/i)
      capturing = true
      started = true
      output.concat(start_codes)
    end
    next
  end

  if line.match?(/^M0?5\b/i)
    capturing = false
    ended = true
    next
  end

  next if line.match?(/^M0?3\b/i)
  next if line.empty?

  line = "M325 S#{power_level}" if line.match?(/^G0?1\s+.*Z-?\d/i)
  line = "M325 S0" if line.match?(/^G0?0\s+Z2(?:\.0+)?/i)

  if x_offset != 0.0 || y_offset != 0.0
    if line.match?(/^G0[01]\b/i)
      line = line.gsub(/X(-?\d+(?:\.\d+)?)/) { "X#{format('%.4f', Regexp.last_match(1).to_f + x_offset)}" }
      line = line.gsub(/Y(-?\d+(?:\.\d+)?)/) { "Y#{format('%.4f', Regexp.last_match(1).to_f + y_offset)}" }
    end
  end

  line = line.sub(/^G01 F120\.00\b/i, "G01 F#{speed}") if speed != 120
  output << line
end

raise "No M03/M3 start found in #{input_file}; refusing to write an empty laser job" unless started
raise "No M05/M5 end found in #{input_file}; refusing to write a partial laser job" unless ended

output.concat(end_codes)
File.open(output_file, "wb") { |file| file << output.join("\n") << "\n" }
puts "Wrote #{output_file} with #{output.size} lines at laser power #{power_level}"

sidecar = "#{output_file}.lz"
if File.exist?(sidecar)
  warn "WARNING: #{sidecar} already exists and may be stale. Upload #{output_file}, or regenerate the .lz sidecar before upload."
end

