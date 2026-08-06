#!/usr/bin/env ruby
require "tmpdir"
require "pathname"
require "shellwords"

args = ARGV.to_a
output_file = args.shift

if output_file.nil? || args.empty?
  warn "Usage: ruby scripts/combine.rb cut/final.nc flatcam/holes.nc:T6 flatcam/cutout.nc:T1"
  exit 1
end

Dir.mktmpdir do |dir|
  temp_files = args.each_with_index.map do |spec, index|
    input, tool = spec.split(":", 2)
    raise "Invalid job #{spec.inspect}; expected file.nc:Tn" unless input && tool

    temp_file = Pathname.new(dir).join("job_#{index}.nc").to_s
    skip_end = 1
    skip_start = index.zero? ? 0 : 1
    command = [
      "ruby", "scripts/post-makera.rb", input, tool, "x=y",
      skip_end.to_s, skip_start.to_s, temp_file
    ]
    puts command.shelljoin
    system(*command) || raise("post-makera failed for #{spec}")
    temp_file
  end

  File.open(output_file, "wb") do |output|
    temp_files.each_with_index do |temp_file, index|
      output << "\n(start: #{args[index]})\n"
      output << File.read(temp_file)
      output << "G00 Z2.0000 F3000\n"
      output << "(end: #{args[index]})\n"
    end
    output << "G0 Z15 F3000\nM5\nG28\nM30\n"
  end
end

puts "Wrote #{output_file}"

