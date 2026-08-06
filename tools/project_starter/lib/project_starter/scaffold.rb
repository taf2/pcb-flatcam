# frozen_string_literal: true

require "fileutils"
require "open3"
require "rbconfig"
require "shellwords"

module ProjectStarter
  class Scaffold
    TEMPLATES = %w[pcb basic ruby go node].freeze

    Result = Struct.new(
      :target_path,
      :template,
      :files,
      :commands,
      :git_initialized,
      :prepared,
      :flatcam_project_created,
      :dry_run,
      keyword_init: true
    )

    attr_reader :target_path, :project_name, :template, :module_name

    def initialize(
      target_path:,
      project_name:,
      template:,
      git:,
      force:,
      dry_run:,
      module_name: nil,
      gerber_zip: nil,
      stock_width: 100,
      stock_height: 70,
      mirror_axis: "y",
      run_prepare: true,
      flatcam_project: false,
      flatcam_exe: nil,
      flatcam_timeout: 300,
      allow_running_flatcam: false,
      keep_flatcam_open: false
    )
      @target_path = File.expand_path(target_path)
      @project_name = project_name
      @template = template.to_s
      @git = git
      @force = force
      @dry_run = dry_run
      @module_name = module_name
      @gerber_zip = gerber_zip && File.expand_path(gerber_zip)
      @stock_width = stock_width
      @stock_height = stock_height
      @mirror_axis = mirror_axis.to_s.downcase
      @run_prepare = run_prepare
      @flatcam_project = flatcam_project
      @flatcam_exe = flatcam_exe
      @flatcam_timeout = flatcam_timeout
      @allow_running_flatcam = allow_running_flatcam
      @keep_flatcam_open = keep_flatcam_open
      @files = []
      @commands = []
      @git_initialized = false
      @prepared = false
      @flatcam_project_created = false
    end

    def create
      validate!

      unless @dry_run
        FileUtils.mkdir_p(target_path)
        template_files.each { |relative_path, content| write_file(relative_path, content) }
        copy_pcb_template if pcb?
        create_pcb_directories if pcb?
        copied_zip = copy_gerber_zip if @gerber_zip
        run_pcb_prepare(copied_zip) if copied_zip && @run_prepare
        run_flatcam_project(copied_zip) if copied_zip && @run_prepare && @flatcam_project
        init_git if @git
      end

      if @dry_run
        template_files.each_key { |relative_path| @files << relative_path }
        @files.concat(pcb_template_files) if pcb?
        @files << File.basename(@gerber_zip) if @gerber_zip
        @commands << prepare_command(File.basename(@gerber_zip)) if @gerber_zip && @run_prepare
        @commands << flatcam_project_command if @gerber_zip && @run_prepare && @flatcam_project
        @commands << "git init" if @git
      end

      Result.new(
        target_path: target_path,
        template: template,
        files: @files,
        commands: @commands,
        git_initialized: @git_initialized,
        prepared: @prepared,
        flatcam_project_created: @flatcam_project_created,
        dry_run: @dry_run
      )
    end

    private

    def validate!
      raise Error, "unknown template `#{template}`; choose one of #{TEMPLATES.join(", ")}" unless TEMPLATES.include?(template)
      raise Error, "project name cannot be blank" if project_name.strip.empty?
      raise Error, "project name must include at least one letter or number" if slug.empty?
      raise Error, "--gerber can only be used with the pcb template" if @gerber_zip && !pcb?
      raise Error, "Gerber zip not found: #{@gerber_zip}" if @gerber_zip && !File.file?(@gerber_zip)
      raise Error, "Expected a .zip Gerber export: #{@gerber_zip}" if @gerber_zip && File.extname(@gerber_zip).downcase != ".zip"
      raise Error, "mirror axis must be x or y" unless %w[x y].include?(@mirror_axis)

      if File.file?(target_path)
        raise Error, "target exists and is a file: #{target_path}"
      end

      if File.directory?(target_path) && !@force
        raise Error, "target directory already exists: #{target_path}"
      end
    end

    def write_file(relative_path, content)
      path = File.join(target_path, relative_path)
      FileUtils.mkdir_p(File.dirname(path))
      File.write(path, content)
      make_executable(path) if relative_path.start_with?("bin/") || relative_path.end_with?(".sh")
      @files << relative_path
    end

    def copy_pcb_template
      source_root = pcb_template_root
      raise Error, "missing PCB template files: #{source_root}" unless File.directory?(source_root)

      pcb_template_files.each do |relative_path|
        source = File.join(source_root, relative_path)
        target = File.join(target_path, relative_path)
        FileUtils.mkdir_p(File.dirname(target))
        FileUtils.cp(source, target)
        make_executable(target) if relative_path.start_with?("scripts/") && %w[.sh .rb].include?(File.extname(relative_path))
        make_executable(target) if %w[prepare.rb prepare-step1.rb stencile.rb].include?(relative_path)
        @files << relative_path
      end
    end

    def create_pcb_directories
      %w[gerber flatcam cut].each do |dirname|
        FileUtils.mkdir_p(File.join(target_path, dirname))
      end
    end

    def copy_gerber_zip
      target = File.join(target_path, File.basename(@gerber_zip))
      FileUtils.cp(@gerber_zip, target) unless File.expand_path(@gerber_zip) == File.expand_path(target)
      @files << File.basename(target)
      target
    end

    def run_pcb_prepare(zip_path)
      command = [RbConfig.ruby, "prepare.rb", File.basename(zip_path), @stock_width.to_s, @stock_height.to_s, @mirror_axis]
      @commands << prepare_command(File.basename(zip_path))
      system(*command, chdir: target_path) || raise(Error, "PCB prepare failed")
      @prepared = true
    end

    def run_flatcam_project(_zip_path)
      command = flatcam_project_command_args
      @commands << flatcam_project_command
      system(*command, chdir: target_path) || raise(Error, "FlatCAM project creation failed")
      @flatcam_project_created = true
    end

    def prepare_command(zip_name)
      "ruby prepare.rb #{Shellwords.escape(zip_name)} #{@stock_width} #{@stock_height} #{@mirror_axis}"
    end

    def flatcam_project_command_args
      args = [RbConfig.ruby, "scripts/create-flatcam-project.rb"]
      args += ["--flatcam-exe", @flatcam_exe] if @flatcam_exe
      args += ["--timeout", @flatcam_timeout.to_s] if @flatcam_timeout
      args << "--allow-running-flatcam" if @allow_running_flatcam
      args << "--keep-open" if @keep_flatcam_open
      args
    end

    def flatcam_project_command
      display_args = ["ruby", "scripts/create-flatcam-project.rb"]
      display_args += ["--flatcam-exe", @flatcam_exe] if @flatcam_exe
      display_args += ["--timeout", @flatcam_timeout.to_s] if @flatcam_timeout
      display_args << "--allow-running-flatcam" if @allow_running_flatcam
      display_args << "--keep-open" if @keep_flatcam_open
      Shellwords.join(display_args)
    end

    def make_executable(path)
      mode = File.stat(path).mode
      File.chmod(mode | 0o755, path)
    rescue SystemCallError
      nil
    end

    def init_git
      return unless command_available?("git")

      stdout, stderr, status = Open3.capture3("git", "init", chdir: target_path)
      unless status.success?
        raise Error, "git init failed: #{stderr.strip.empty? ? stdout.strip : stderr.strip}"
      end

      @commands << "git init"
      @git_initialized = true
    end

    def command_available?(name)
      exts = ENV.fetch("PATHEXT", "").split(";")
      exts = [""] if exts.empty?
      ENV.fetch("PATH", "").split(File::PATH_SEPARATOR).any? do |dir|
        exts.any? { |ext| File.executable?(File.join(dir, "#{name}#{ext}")) }
      end
    end

    def template_files
      base_files.merge(send("#{template}_files"))
    end

    def pcb_template_root
      File.expand_path("../../templates/pcb", __dir__)
    end

    def pcb_template_files
      return [] unless File.directory?(pcb_template_root)

      Dir.glob(File.join(pcb_template_root, "**", "*"), File::FNM_DOTMATCH).filter_map do |path|
        next if File.directory?(path)

        path.delete_prefix("#{pcb_template_root}#{File::SEPARATOR}").tr("\\", "/")
      end.sort
    end

    def pcb?
      template == "pcb"
    end

    def base_files
      {
        ".gitattributes" => "* text=auto eol=lf\n",
        ".gitignore" => gitignore,
        ".editorconfig" => editorconfig,
        ".env.example" => "# Copy to .env for local settings.\n",
        "README.md" => readme,
        "docs/notes.md" => notes,
        "scripts/setup.ps1" => setup_ps1,
        "scripts/setup.sh" => setup_sh
      }
    end

    def basic_files
      {
        "src/.gitkeep" => "",
        "test/.gitkeep" => ""
      }
    end

    def pcb_files
      {
        "README.md" => pcb_readme,
        "docs/notes.md" => pcb_notes,
        "scripts/setup.ps1" => pcb_setup_ps1,
        "scripts/setup.sh" => pcb_setup_sh,
        "gerber/.gitkeep" => "",
        "flatcam/.gitkeep" => "",
        "cut/.gitkeep" => ""
      }
    end

    def ruby_files
      require_name = underscore(slug)

      {
        "Gemfile" => "source \"https://rubygems.org\"\n\ngem \"rake\"\ngem \"minitest\"\n",
        "Rakefile" => ruby_rakefile,
        ".ruby-version" => "#{RUBY_VERSION}\n",
        "lib/#{require_name}.rb" => ruby_library(require_name),
        "test/#{require_name}_test.rb" => ruby_test(require_name),
        "bin/console" => ruby_console(require_name)
      }
    end

    def go_files
      module_path = module_name || slug

      {
        "go.mod" => "module #{module_path}\n\ngo 1.22\n",
        "cmd/#{slug}/main.go" => go_main,
        "internal/.gitkeep" => ""
      }
    end

    def node_files
      package_name = module_name || slug

      {
        "package.json" => node_package(package_name),
        "src/index.js" => node_index,
        "test/index.test.js" => node_test
      }
    end

    def readme
      <<~README
        # #{title}

        ## Getting Started

        ```bash
        ./scripts/setup.sh
        ```

        On Windows:

        ```powershell
        ./scripts/setup.ps1
        ```

        ## Notes

        Capture decisions and setup details in `docs/notes.md`.
      README
    end

    def notes
      <<~NOTES
        # #{title} Notes

        ## Decisions

        - Created with `project-starter` using the `#{template}` template.
      NOTES
    end

    def setup_ps1
      <<~POWERSHELL
        $ErrorActionPreference = "Stop"

        Write-Host "Setup complete for #{title}."
      POWERSHELL
    end

    def setup_sh
      <<~SH
        #!/usr/bin/env sh
        set -eu

        echo "Setup complete for #{title}."
      SH
    end

    def editorconfig
      <<~EDITORCONFIG
        root = true

        [*]
        charset = utf-8
        end_of_line = lf
        insert_final_newline = true
        indent_style = space
        indent_size = 2
      EDITORCONFIG
    end

    def gitignore
      lines = [
        ".DS_Store",
        "Thumbs.db",
        "",
        ".env",
        ".env.*",
        "!.env.example",
        "",
        "tmp/",
        "log/",
        "coverage/",
        "dist/",
        "build/"
      ]

      case template
      when "pcb"
        lines += [
          "",
          "gerber/prepared/",
          "gerber/ready/",
          "flatcam/*.status.txt",
          "flatcam/*.reference*.nc",
          "*.FlatPrj",
          "Project_*_start.FlatPrj"
        ]
      when "ruby"
        lines += ["", ".bundle/", "vendor/bundle/", "*.gem", "pkg/"]
      when "go"
        lines += ["", "#{slug}.exe", "#{slug}", "*.test"]
      when "node"
        lines += ["", "node_modules/", "npm-debug.log*", "yarn-error.log*", ".next/", ".vite/"]
      end

      "#{lines.join("\n")}\n"
    end

    def pcb_readme
      <<~README
        # #{title}

        PCB project workspace for the EasyEDA -> Gerber -> FlatCAM -> Carvera flow.

        ## One-Shot Setup

        If this project was created with a Gerber zip, setup has already run.

        If you copied the zip in later:

        ```powershell
        .\\scripts\\setup.ps1
        ```

        Or from Cygwin/Git Bash:

        ```bash
        ./scripts/setup.sh
        ```

        Both setup scripts look for a single `Gerber_*.zip` in the project root and run:

        ```bash
        ruby prepare.rb ZIP 100 70 y
        ```

        ## After Setup

        Open FlatCAM with the generated startup script:

        ```powershell
        .\\open-flatcam.ps1
        ```

        Or:

        ```bash
        sh open-flatcam.sh
        ```

        Use files from `gerber/ready/` in FlatCAM. Save FlatCAM G-code outputs into `flatcam/`, then run `scripts/gen.all.ps1` or `scripts/gen.all.sh` to write Carvera-ready files into `cut/`.
      README
    end

    def pcb_notes
      <<~NOTES
        # #{title} Notes

        ## Project

        - Created with `project-starter` using the `pcb` template.
        - Default stock: #{@stock_width} mm x #{@stock_height} mm.
        - Default mirror axis: #{@mirror_axis}.
      NOTES
    end

    def pcb_setup_ps1
      <<~POWERSHELL
        param(
          [string]$Zip = "",
          [double]$StockWidth = #{@stock_width},
          [double]$StockHeight = #{@stock_height},
          [ValidateSet("x","y")][string]$MirrorAxis = "#{@mirror_axis}"
        )

        $ErrorActionPreference = "Stop"
        $Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
        Set-Location $Root

        if ($Zip -eq "") {
          $zips = @(Get-ChildItem -Path $Root -Filter "Gerber_*.zip" -File)
          if ($zips.Count -ne 1) {
            throw "Expected exactly one Gerber_*.zip in $Root, found $($zips.Count). Pass -Zip path\\to\\Gerber.zip."
          }
          $Zip = $zips[0].FullName
        }

        ruby prepare.rb $Zip $StockWidth $StockHeight $MirrorAxis
      POWERSHELL
    end

    def pcb_setup_sh
      <<~SH
        #!/usr/bin/env sh
        set -eu

        cd "$(dirname "$0")/.."

        ZIP="${1:-}"
        STOCK_WIDTH="${STOCK_WIDTH:-#{@stock_width}}"
        STOCK_HEIGHT="${STOCK_HEIGHT:-#{@stock_height}}"
        MIRROR_AXIS="${MIRROR_AXIS:-#{@mirror_axis}}"

        if [ -z "$ZIP" ]; then
          set -- Gerber_*.zip
          if [ "$#" -ne 1 ] || [ ! -f "$1" ]; then
            echo "Expected exactly one Gerber_*.zip in $(pwd). Pass the zip path as the first argument." >&2
            exit 1
          fi
          ZIP="$1"
        fi

        ruby prepare.rb "$ZIP" "$STOCK_WIDTH" "$STOCK_HEIGHT" "$MIRROR_AXIS"
      SH
    end

    def ruby_rakefile
      <<~RUBY
        require "rake/testtask"

        Rake::TestTask.new do |task|
          task.libs << "test"
          task.pattern = "test/**/*_test.rb"
        end

        task default: :test
      RUBY
    end

    def ruby_library(require_name)
      module_name = ruby_module_name(require_name)

      <<~RUBY
        # frozen_string_literal: true

        module #{module_name}
          VERSION = "0.1.0"
        end
      RUBY
    end

    def ruby_test(require_name)
      module_name = ruby_module_name(require_name)

      <<~RUBY
        # frozen_string_literal: true

        require "minitest/autorun"
        require_relative "../lib/#{require_name}"

        class #{module_name}Test < Minitest::Test
          def test_has_version
            refute_nil #{module_name}::VERSION
          end
        end
      RUBY
    end

    def ruby_console(require_name)
      <<~RUBY
        #!/usr/bin/env ruby
        # frozen_string_literal: true

        require_relative "../lib/#{require_name}"

        puts "#{title} loaded."
      RUBY
    end

    def go_main
      <<~GO
        package main

        import "fmt"

        func main() {
        	fmt.Println("#{title}")
        }
      GO
    end

    def node_package(package_name)
      <<~JSON
        {
          "name": "#{package_name}",
          "version": "0.1.0",
          "type": "module",
          "scripts": {
            "start": "node src/index.js",
            "test": "node --test"
          }
        }
      JSON
    end

    def node_index
      <<~JS
        export function main() {
          return "#{title}";
        }

        if (import.meta.url === `file://${process.argv[1]}`) {
          console.log(main());
        }
      JS
    end

    def node_test
      <<~JS
        import assert from "node:assert/strict";
        import test from "node:test";
        import { main } from "../src/index.js";

        test("main returns the project name", () => {
          assert.equal(main(), "#{title}");
        });
      JS
    end

    def title
      project_name.split(/[-_\s]+/).reject(&:empty?).map(&:capitalize).join(" ")
    end

    def slug
      project_name.downcase.gsub(/[^a-z0-9]+/, "-").gsub(/\A-|-+\z/, "")
    end

    def underscore(value)
      value.gsub("-", "_")
    end

    def camelize(value)
      value.split("_").map(&:capitalize).join
    end

    def ruby_module_name(require_name)
      name = camelize(require_name)
      name.match?(/\A[A-Z]/) ? name : "Project#{name}"
    end
  end
end

