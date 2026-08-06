#!/usr/bin/env ruby
require "fileutils"
require "optparse"
require "pathname"
require "rbconfig"
require "shellwords"

ROOT = File.expand_path(__dir__)
DEFAULT_POWER = 20
DEFAULT_SPEED = 120
DEFAULT_X_OFFSET = -0.5
DEFAULT_Y_OFFSET = 0.3
DEFAULT_DWELL_MS = 150
DEFAULT_OFF_DWELL_MS = 0
DEFAULT_REPEAT = 1

options = {
  power: DEFAULT_POWER,
  speed: DEFAULT_SPEED,
  x_offset: DEFAULT_X_OFFSET,
  y_offset: DEFAULT_Y_OFFSET,
  dwell_ms: DEFAULT_DWELL_MS,
  off_dwell_ms: DEFAULT_OFF_DWELL_MS,
  repeat: DEFAULT_REPEAT
}

parser = OptionParser.new do |opts|
  opts.banner = "Usage: ruby stencile.rb flatcam/stencil.nc [power=20] [speed=120] [x_offset=-0.5] [y_offset=0.3] [options]"
  opts.on("--power N", Integer, "Laser power percent") { |value| options[:power] = value }
  opts.on("--speed N", Integer, "Cut speed") { |value| options[:speed] = value }
  opts.on("--x-offset N", Float, "X offset in mm") { |value| options[:x_offset] = value }
  opts.on("--y-offset N", Float, "Y offset in mm") { |value| options[:y_offset] = value }
  opts.on("--dwell-ms N", Integer, "Delay after laser-on in milliseconds") { |value| options[:dwell_ms] = value }
  opts.on("--off-dwell-ms N", Integer, "Delay after laser-off in milliseconds") { |value| options[:off_dwell_ms] = value }
  opts.on("--repeat N", Integer, "Repeat closed contours this many total passes") { |value| options[:repeat] = value }
end

parser.parse!(ARGV)

input_arg = ARGV[0]
options[:power] = ARGV[1].to_i if ARGV[1]
options[:speed] = ARGV[2].to_i if ARGV[2]
options[:x_offset] = ARGV[3].to_f if ARGV[3]
options[:y_offset] = ARGV[4].to_f if ARGV[4]

if input_arg.nil?
  warn parser
  exit 1
end

input_path = File.expand_path(input_arg, ROOT)
unless File.exist?(input_path)
  warn "Stencil source not found: #{input_path}"
  exit 1
end

FileUtils.mkdir_p(File.join(ROOT, "cut"))
output_path = File.join(ROOT, "cut", File.basename(input_path))

command = [
  RbConfig.ruby,
  File.join(ROOT, "scripts", "post-stencile-makera.rb"),
  input_path,
  options[:power].to_s,
  options[:x_offset].to_s,
  options[:y_offset].to_s,
  options[:speed].to_s,
  options[:dwell_ms].to_s,
  options[:repeat].to_s,
  options[:off_dwell_ms].to_s,
  output_path
]

puts command.shelljoin
system(*command) || abort("Stencil laser post-processing failed.")
puts "Stencil output: #{output_path}"

