# frozen_string_literal: true

require "optparse"
require_relative "../project_starter"

module ProjectStarter
  class CLI
    def initialize(argv, out: $stdout, err: $stderr)
      @argv = argv.dup
      @out = out
      @err = err
    end

    def run
      options = {
        parent: Dir.pwd,
        template: "pcb",
        git: true,
        force: false,
        dry_run: false,
        module_name: nil,
        gerber_zip: nil,
        stock: [100, 70],
        mirror_axis: "y",
        prepare: true,
        flatcam_project: true,
        flatcam_exe: nil,
        flatcam_timeout: 300,
        allow_running_flatcam: false,
        keep_flatcam_open: false
      }

      parser = build_parser(options)
      parser.parse!(@argv)

      project_arg = @argv.shift
      raise Error, "missing project name" unless project_arg
      gerber_arg = @argv.shift
      raise Error, "pass the Gerber zip either as an argument or with --gerber, not both" if gerber_arg && options[:gerber_zip]
      options[:gerber_zip] ||= gerber_arg
      raise Error, "unexpected arguments: #{@argv.join(" ")}" unless @argv.empty?

      target_path = File.expand_path(project_arg, options[:parent])
      project_name = File.basename(target_path)

      scaffold = Scaffold.new(
        target_path: target_path,
        project_name: project_name,
        template: options[:template],
        git: options[:git],
        force: options[:force],
        dry_run: options[:dry_run],
        module_name: options[:module_name],
        gerber_zip: options[:gerber_zip],
        stock_width: options[:stock][0],
        stock_height: options[:stock][1],
        mirror_axis: options[:mirror_axis],
        run_prepare: options[:prepare],
        flatcam_project: options[:flatcam_project],
        flatcam_exe: options[:flatcam_exe],
        flatcam_timeout: options[:flatcam_timeout],
        allow_running_flatcam: options[:allow_running_flatcam],
        keep_flatcam_open: options[:keep_flatcam_open]
      )

      result = scaffold.create
      print_result(result)
      0
    rescue OptionParser::InvalidOption, OptionParser::InvalidArgument, OptionParser::MissingArgument, Error => e
      @err.puts "project-starter: #{e.message}"
      @err.puts "Try `project-starter --help` for usage."
      1
    end

    private

    def build_parser(options)
      OptionParser.new do |opts|
        opts.banner = "Usage: project-starter [options] PROJECT_NAME [GERBER_ZIP]"
        opts.separator ""
        opts.separator "Templates: #{Scaffold::TEMPLATES.join(", ")}"
        opts.separator ""

        opts.on("-p", "--parent DIR", "Create the project under DIR.") do |dir|
          options[:parent] = dir
        end

        opts.on("-t", "--template NAME", "Template to use. Default: pcb.") do |template|
          options[:template] = template
        end

        opts.on("--gerber ZIP", "EasyEDA Gerber export zip for PCB setup.") do |zip|
          options[:gerber_zip] = zip
        end

        opts.on("--stock WIDTHxHEIGHT", "PCB stock size in mm. Default: 100x70.") do |stock|
          options[:stock] = parse_stock(stock)
        end

        opts.on("--mirror-axis AXIS", "Mirror axis for bottom PCB files. Default: y.") do |axis|
          axis = axis.downcase
          raise OptionParser::InvalidArgument, "--mirror-axis must be x or y" unless %w[x y].include?(axis)

          options[:mirror_axis] = axis
        end

        opts.on("--[no-]prepare", "Run PCB prepare.rb when a Gerber zip is provided. Default: true.") do |prepare|
          options[:prepare] = prepare
        end

        opts.on("--[no-]flatcam-project", "After PCB prepare, launch FlatCAM and save Project_*_start.FlatPrj. Default: true.") do |flatcam_project|
          options[:flatcam_project] = flatcam_project
        end

        opts.on("--flatcam-exe PATH", "FlatCAM executable path. Default: FLATCAM_EXE or C:/Users/taf2/Documents/FlatCAM/FlatCAM.exe.") do |path|
          options[:flatcam_exe] = path
        end

        opts.on("--flatcam-timeout SECONDS", Integer, "Seconds to wait for FlatCAM to save the project. Default: 300.") do |seconds|
          options[:flatcam_timeout] = seconds
        end

        opts.on("--allow-running-flatcam", "Allow creating the project while another FlatCAM process is already running.") do
          options[:allow_running_flatcam] = true
        end

        opts.on("--keep-flatcam-open", "Do not close the FlatCAM process started by project-starter.") do
          options[:keep_flatcam_open] = true
        end

        opts.on("--module NAME", "Module/package name for language templates.") do |name|
          options[:module_name] = name
        end

        opts.on("--[no-]git", "Initialize a git repository. Default: true.") do |git|
          options[:git] = git
        end

        opts.on("--force", "Allow an existing directory and overwrite generated files.") do
          options[:force] = true
        end

        opts.on("--dry-run", "Print what would be created without writing files.") do
          options[:dry_run] = true
        end

        opts.on("-v", "--version", "Print version.") do
          @out.puts ProjectStarter::VERSION
          exit 0
        end

        opts.on("-h", "--help", "Print help.") do
          @out.puts opts
          exit 0
        end
      end
    end

    def parse_stock(value)
      match = value.match(/\A\s*(\d+(?:\.\d+)?)\s*x\s*(\d+(?:\.\d+)?)\s*\z/i)
      raise OptionParser::InvalidArgument, "--stock must look like 100x70" unless match

      [match[1], match[2]]
    end

    def print_result(result)
      action = result.dry_run ? "Would create" : "Created"
      @out.puts "#{action} #{result.target_path}"

      unless result.files.empty?
        @out.puts ""
        @out.puts "Files:"
        result.files.each { |file| @out.puts "  #{file}" }
      end

      unless result.commands.empty?
        @out.puts ""
        @out.puts "Commands:"
        result.commands.each { |command| @out.puts "  #{command}" }
      end

      @out.puts ""
      @out.puts "Next:"
      @out.puts "  cd #{result.target_path}"

      if result.template == "pcb"
        if result.flatcam_project_created
          @out.puts "  Open the generated Project_*_start.FlatPrj in FlatCAM"
        elsif result.prepared
          @out.puts "  .\\open-flatcam.ps1"
          @out.puts "  # or: sh open-flatcam.sh"
        else
          @out.puts "  .\\scripts\\setup.ps1"
        end
      end

      @out.puts "  git status" if result.git_initialized
    end
  end
end

