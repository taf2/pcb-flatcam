#!/usr/bin/env ruby

input_file = ARGV[0]
tool_spec = ARGV[1] || "T1"
depth_rules = ARGV[2]
skip_end = ARGV[3].to_i == 1
skip_start = ARGV[4].to_i == 1
output_file = ARGV[5] || input_file.sub(%r{(^|/)flatcam(/|$)|(^|\\)flatcam(\\|$)}) { |m| m.tr("\\", "/").sub("flatcam", "cut") }

if input_file.nil?
  warn "Usage: ruby scripts/post-makera.rb flatcam/input.nc T2 [from=to;from=to|x=y] [skip_end] [skip_start] [output.nc]"
  exit 1
end

tool, feedrate = tool_spec.split(":", 2)
depth_rules = nil if depth_rules == "x=y"
depths = (depth_rules || "").split(";").reject(&:empty?).map do |rule|
  from, to = rule.split("=", 2)
  raise "Invalid depth rule #{rule.inspect}; expected from=to" unless from && to
  [from, to]
end

start_codes = if skip_start
  [
    "#{tool} M6",
    "M3 S16000"
  ]
else
  [
    "(Machine)",
    "(  vendor: Makera)",
    "(  model: Carvera 3-axis)",
    "(  description: Makera Carvera 3-axis)",
    "G01 F3000",
    "G90 G94",
    "G17",
    "G21",
    "",
    "#{tool} M6",
    "G00 X32.1227 Y38.9615 Z5.0000 F900",
    "M3 S12000"
  ]
end

end_codes = if skip_end
  ["M5"]
else
  ["G0 Z15 F3000", "M5", "G28", "M30"]
end

output = []
capturing = false
started = false
ended = false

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
    output.concat(end_codes)
    next
  end

  if line.match?(/^G0[01]\s+.*Z-?\d/i)
    depths.each { |from, to| line = line.gsub(from, to) }

    if feedrate
      z_value = line[/Z(-?\d+(?:\.\d+)?)/, 1].to_f
      line += z_value <= 0 ? " #{feedrate}" : " F3000"
    end
  end

  output << line
end

raise "No M03/M3 start found in #{input_file}; refusing to write an empty job" unless started
raise "No M05/M5 end found in #{input_file}; refusing to write a partial job" unless ended || skip_end

File.open(output_file, "wb") { |file| file << output.join("\n") << "\n" }
puts "Wrote #{output_file} with #{output.size} lines for #{tool}"

