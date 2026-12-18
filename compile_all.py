'''
Compile a given solution against ALL installed
versions of Source (aside from any explicitly
ignored)

Pass an sln file (Visual Studio Solution) of plugins for eWater Source to the script and override 
any path parameters as necessary.

Creates a directory tree of the plugins compiled against each version, eg:

Compiled
|
+--- Source 3.5.0.646
+--- Source 3.4.3.540

where each directory contains the compiled output + dependencies - dependencies available from Source itself.

By default, all installed versions of Source will be targeted. To ignore versions that are known to be incompatible,
add a file, named like the solution file, with an additional extension: .ignore. Each line of this file should be a pattern for ignoring Source versions. For example, if your solution is MyPlugins.sln, you could have a file named MyPlugins.sln.ignore with contents like
2*
3.0*
Catchments

to ignore all releases of Source 2, any releases of 3.0 and Source Catchments.

Note: To make use of this script, all projects in the solution need to have the following characteristics:
1: The projects should pick up all Source dependencies (eg TIME.dll, RiverSystem.dll) from a directory that
is writable by you and ISN'T the installed location of Source (which is tied to a particular version).
Eg <solutionpath>\\References

2: The projects should all output to a common directory. If there is just one project, or one project that
depends on your others, then this can be a bin\\Debug folder. If there are multiple, independent projects,
then this should be a separate directory, eg: <solutionpath>\\Output

For usage information, run with -help:

python compile_all.py -h
'''
import os
import re
import sys
import json
import struct
import fnmatch
import argparse
import subprocess
import tempfile
import logging
from glob import glob
from shutil import copyfile,rmtree,copytree
from typing import List, Optional, Tuple, Dict

logger = logging.getLogger(__name__)

# Excepts solution in CWD!

def parse_version_string(basename, prefix):
	"""Strip `prefix` from a version-directory basename to get the version string.
	'Source 6.1.0' + 'Source ' -> '6.1.0'; 'BinSource6.1.0' + 'BinSource' -> '6.1.0'.
	Returns the basename unchanged if the prefix is absent."""
	if basename.startswith(prefix):
		return basename[len(prefix):]
	return basename

def discover_versions(ewater, prefix):
	"""Return sorted version directories under `ewater` matching `<prefix>*`,
	filtered to plausible Source version numbers."""
	candidates = sorted(glob(os.path.join(ewater, prefix + '*')))
	return [v for v in candidates
		if valid_version(parse_version_string(os.path.basename(v), prefix).split('.'))]

def unique_versions(all_versions:List[str], num_elements:int, prefix:str) -> List[str]:
	# Iterate sorted so the LAST write per key is the lexicographically-last full
	# path — makes "keep the highest build number" order-independent.
	uniq_versions = {}
	for v in sorted(all_versions):
		v_num = parse_version_string(os.path.basename(v), prefix)
		v_num = '.'.join(v_num.split('.')[:num_elements])
		uniq_versions[v_num] = v
	return sorted(uniq_versions.values())

def select_versions(version_info: list, patterns: List[str]) -> list:
	"""Keep only the (fullpath, shortname, custom) entries whose shortname matches any glob in
	`patterns`. Backs the --only switch; order is preserved."""
	return [v for v in version_info if any(fnmatch.fnmatch(v[1], p) for p in patterns)]

MAX_VERSION = [7, 99, 4]

def valid_version(components):
	for comp, max_v in zip(components[:len(MAX_VERSION)], MAX_VERSION):
		try:
			comp = int(comp)
		except (ValueError, TypeError):
			logger.info('%s is not a valid Source version number.' % '.'.join(map(str, components)))
			return False
		if comp > max_v:
			logger.info('%s exceeds MAX_VERSION.' % '.'.join(map(str, components)))
			return False
	return True

def resolve_in_worktree(worktree_path, relpath):
	"""Resolve a build path (refpath/source/solution) relative to a worktree root."""
	return os.path.normpath(os.path.join(worktree_path, relpath))

LAST_FAILS_FN = '_last_fails.txt'
def clear_directory(folder):
	for the_file in os.listdir(folder):
		file_path = os.path.join(folder, the_file)
		try:
			if os.path.isfile(file_path):
				os.unlink(file_path)
			elif os.path.isdir(file_path): rmtree(file_path)
		except Exception as e:
			logger.warning('Failed to clear %s: %s' % (file_path, e))
		
def flatten_subdirectory(parent, subdir_name, ref_sizes=None, reference_roots=(), always_keep=()):
	"""Merge contents of parent/subdir_name/ into parent/, then remove the subdirectory.
	The .NET 8 SDK copies all referenced assemblies into the output, so the subdirectory
	contains Source DLLs that we don't want in the compiled output. We skip files that are
	identical to Source references (same name AND size). Files with the same name but
	different size are kept — Veneer needs a different version than Source ships.

	Inside the subdirectory's own folders, a file is also skipped when it is identical to
	Source's file at the same relative path under one of reference_roots (see
	copy_tree_filtered). Names matching always_keep are never skipped."""
	subdir_path = os.path.join(parent, subdir_name)
	if not os.path.isdir(subdir_path):
		return
	ref_sizes = ref_sizes or {}
	logger.info('Flattening %s/ into %s' % (subdir_name, parent))
	copied = 0
	skipped = 0
	for item in os.listdir(subdir_path):
		src = os.path.join(subdir_path, item)
		dst = os.path.join(parent, item)
		if not os.path.isdir(src) and is_same_as_reference(src, ref_sizes):
			skipped += 1
			continue
		if os.path.isdir(src):
			if os.path.exists(dst):
				# Merge directory contents, filtering references
				for sub_item in os.listdir(src):
					sub_src = os.path.join(src, sub_item)
					sub_dst = os.path.join(dst, sub_item)
					sub_rel = os.path.join(item, sub_item)
					if os.path.isdir(sub_src):
						if os.path.exists(sub_dst):
							rmtree(sub_dst)
						done, left = copy_tree_filtered(sub_src, sub_dst, sub_rel, reference_roots, always_keep)
						copied += done
						skipped += left
						continue
					if is_same_as_reference(sub_src, ref_sizes) or \
							is_same_as_source_file(sub_src, sub_rel, reference_roots, always_keep):
						skipped += 1
						continue
					copyfile(sub_src, sub_dst)
					copied += 1
			else:
				done, left = copy_tree_filtered(src, dst, item, reference_roots, always_keep)
				copied += done
				skipped += left
		else:
			copyfile(src, dst)
			copied += 1
	logger.info('  Copied %d items, skipped %d Source references' % (copied, skipped))
	rmtree(subdir_path)

def copy_references(source, dest, min_files=1):
	logger.info('Copying references from %s to %s' % (source, dest))
	if not os.path.exists(dest):
		os.mkdir(dest)
	assemblies = glob(source + os.path.sep + "*.exe") + glob(source + os.path.sep + "*.dll")
	assert len(assemblies) >= min_files, f'Expected at least {min_files} binaries in {source}'
	for a in assemblies:
		copyfile(a, dest + os.path.sep + os.path.basename(a))
	return [os.path.basename(a) for a in assemblies]

def matches_any(name, patterns):
	"""Case-insensitive glob match of a basename against a list of patterns."""
	lowered = name.lower()
	return any(fnmatch.fnmatch(lowered, p.lower()) for p in patterns)

def build_reference_sizes(ref_basenames, refpath, always_keep=()):
	"""Build a dict of {basename: filesize} for Source reference assemblies.
	Used to distinguish identical Source DLLs (skip) from different-version
	NuGet DLLs that happen to share a name (keep).

	Names matching always_keep are omitted, which makes is_same_as_reference report False
	for them so they are always harvested. Needed for runtime files the plugin must ship
	beside its own executable even though Source has an identical copy (e.g. the Firebird
	and ICU natives, which the OS loader will only find in the app directory)."""
	sizes = {}
	for name in ref_basenames:
		if always_keep and matches_any(name, always_keep):
			continue
		# Check main refpath and Plugins subdir
		for candidate in [os.path.join(refpath, name), os.path.join(refpath, 'Plugins', name)]:
			if os.path.isfile(candidate):
				sizes[name] = os.path.getsize(candidate)
				break
	return sizes

def is_same_as_reference(filepath, ref_sizes):
	"""Return True if the file matches a Source reference (same name and size)."""
	name = os.path.basename(filepath)
	if name not in ref_sizes:
		return False
	return os.path.getsize(filepath) == ref_sizes[name]

def is_same_as_source_file(filepath, relpath, reference_roots, always_keep=()):
	"""Return True if a reference root holds a file at the same relative path and of the
	same size: Source's own copy of a file the build put in a subfolder of its output.
	A name matching always_keep is never the same, so it is always harvested."""
	if always_keep and matches_any(os.path.basename(filepath), always_keep):
		return False
	size = os.path.getsize(filepath)
	for root in reference_roots:
		candidate = os.path.join(root, relpath)
		if os.path.isfile(candidate) and os.path.getsize(candidate) == size:
			return True
	return False

def copy_tree_filtered(src, dst, relpath, reference_roots, always_keep=()):
	"""Copy the folder src to dst, leaving out every file identical to Source's file at
	the same relative path (is_same_as_source_file). relpath is src's path relative to the
	top of the output, which is also where Source keeps its copy relative to a reference
	root. A folder left with nothing is not created. With no reference roots this is a
	plain copy. Returns (files copied, files skipped)."""
	if not reference_roots:
		copytree(src, dst)
		return sum(len(files) for _d, _dirs, files in os.walk(dst)), 0
	copied = 0
	skipped = 0
	for dirpath, _dirnames, filenames in os.walk(src):
		rel_dir = os.path.relpath(dirpath, src)
		for name in filenames:
			source_file = os.path.join(dirpath, name)
			rel = os.path.normpath(os.path.join(relpath, rel_dir, name))
			if is_same_as_source_file(source_file, rel, reference_roots, always_keep):
				skipped += 1
				continue
			target_dir = os.path.normpath(os.path.join(dst, rel_dir))
			os.makedirs(target_dir, exist_ok=True)
			copyfile(source_file, os.path.join(target_dir, name))
			copied += 1
	return copied, skipped

def harvest_artifacts(effective_source, version_dest, references, ref_sizes, reference_roots,
		always_keep=(), keep=False):
	"""Copy the build output in effective_source into version_dest, leaving out Source's
	own files unless keep is set.

	At the top level: with ref_sizes (CoreWCF), a file with the same name AND size as a
	staged reference is left out; without (WCF), any file named like a staged reference
	is, less the always_keep names. In subfolders, at any depth: a file identical to
	Source's file at the same relative path under one of reference_roots is left out
	(copy_tree_filtered), and always_keep names are kept."""
	for artifact in glob(effective_source + os.path.sep + "*"):
		basename = os.path.basename(artifact)
		if not keep:
			if ref_sizes:
				# CoreWCF: skip only if identical to Source reference
				if not os.path.isdir(artifact) and is_same_as_reference(artifact, ref_sizes):
					continue
			else:
				# WCF: original basename-only filter, less the always-keep names
				if basename in references and not (always_keep and matches_any(basename, always_keep)):
					continue
		try:
			the_dest = version_dest + os.path.sep + basename
			if os.path.isdir(artifact):
				if os.path.exists(the_dest):
					rmtree(the_dest)
				copy_tree_filtered(artifact, the_dest, basename,
						() if keep else reference_roots, always_keep)
			else:
				copyfile(artifact, the_dest)
		except:
			logger.error('Error copying %s to %s' % (artifact, the_dest))
			raise

def get_custom(include_pattern):
	if len(include_pattern) == 2:
		return (include_pattern[0],include_pattern[1],True)

	return include_pattern[0],include_pattern[1],include_pattern[2]

# --- Version parsing helpers ---

def get_major_minor_version(version_str: str) -> Tuple[int, int]:
	"""Parse a version string like 'Source 6.1.0.12345' or '5.61.0' into (major, minor)."""
	# Strip 'Source ' prefix if present
	v = version_str.strip()
	if v.lower().startswith('source '):
		v = v[len('source '):]
	parts = v.split('.')
	return (int(parts[0]), int(parts[1]))

def determine_branch(version_info_entry: tuple, corewcf_min_version: Tuple[int, int], prefix: str = '') -> str:
	"""Return 'wcf' or 'corewcf' based on version threshold.
	version_info_entry is (fullpath, version_name, custom).
	Custom entries without effective_version default to 'wcf'.
	prefix is the source-dir prefix (e.g. 'BinSource' or 'Source ') used to
	strip directory-name prefixes before parsing major.minor."""
	fullpath, version, custom = version_info_entry
	is_custom = True if hasattr(custom, '__len__') else custom

	effective_version = None
	if is_custom and hasattr(custom, '__len__'):
		effective_version = custom
	elif not is_custom:
		# Standard discovered version: strip the configured prefix before parsing
		effective_version = parse_version_string(version, prefix)

	if effective_version is None:
		# Custom entry without effective_version — default to WCF
		return 'wcf'

	try:
		major, minor = get_major_minor_version(effective_version)
		if (major, minor) >= corewcf_min_version:
			return 'corewcf'
		else:
			return 'wcf'
	except (ValueError, IndexError):
		return 'wcf'

def group_versions_by_branch(version_info: list, corewcf_min_version: Tuple[int, int], prefix: str = '') -> Dict[str, list]:
	"""Group version_info entries into {'wcf': [...], 'corewcf': [...]}."""
	groups: Dict[str, list] = {'wcf': [], 'corewcf': []}
	for entry in version_info:
		branch_key = determine_branch(entry, corewcf_min_version, prefix)
		groups[branch_key].append(entry)
	return groups

def compute_build_plan(branch_groups, branch_names, worktrees, current_branch):
	"""Return an ordered list of build-group dicts:
	{branch_key, target_branch, worktree_path (None => create temp), is_temp, versions}.
	Existing worktrees are reused (built in place); missing ones are flagged for
	temp creation. The current branch's group is ordered first."""
	plan = []
	for branch_key in ('wcf', 'corewcf'):
		versions = branch_groups.get(branch_key) or []
		if not versions:
			continue
		target_branch = branch_names[branch_key]
		wt = worktrees.get(target_branch)
		plan.append({
			'branch_key': branch_key,
			'target_branch': target_branch,
			'worktree_path': wt,
			'is_temp': wt is None,
			'versions': versions,
		})
	plan.sort(key=lambda g: 0 if g['target_branch'] == current_branch else 1)
	return plan

# --- Git operation helpers ---

def get_current_branch() -> str:
	result = subprocess.run(['git', 'rev-parse', '--abbrev-ref', 'HEAD'],
		capture_output=True, text=True, check=True)
	return result.stdout.strip()

def create_patch() -> Optional[str]:
	"""Return git diff HEAD content, or None if no changes."""
	result = subprocess.run(['git', 'diff', 'HEAD'], capture_output=True, text=True, check=True)
	return result.stdout if result.stdout.strip() else None

def save_patch_to_temp(content: str) -> str:
	"""Write patch content to a temp file (outside repo). Returns path."""
	fd, path = tempfile.mkstemp(suffix='.patch', prefix='compile_all_')
	with os.fdopen(fd, 'w') as f:
		f.write(content)
	return path

def make_temp_worktree(branch):
	"""Create a detached temp worktree at origin/<branch> (or <branch>) and return its path."""
	tmp = tempfile.mkdtemp(prefix='compile_all_wt_')
	# Prefer the remote ref so a fresh CI clone (only local `master`) still resolves it.
	ref = branch
	if subprocess.run(['git', 'rev-parse', '--verify', '--quiet', 'origin/' + branch],
			capture_output=True).returncode == 0:
		ref = 'origin/' + branch
	res = subprocess.run(['git', 'worktree', 'add', '--detach', tmp, ref],
		capture_output=True, text=True)
	if res.returncode != 0:
		raise RuntimeError('git worktree add failed for %s: %s' % (ref, res.stderr))
	logger.info('Created temp worktree %s at %s' % (tmp, ref))
	return tmp

def carry_dirty_changes(worktree):
	"""Best-effort apply of the orchestrator tree's dirty diff into a temp worktree.
	Only called for temp worktrees; reused long-lived worktrees already build in place dirty."""
	patch = create_patch()
	if not patch:
		return
	patch_path = save_patch_to_temp(patch)
	res = subprocess.run(['git', '-C', worktree, 'apply', '--reject', '--whitespace=nowarn', patch_path],
		capture_output=True, text=True)
	if res.returncode != 0:
		logger.warning('Dirty changes did not apply cleanly to temp worktree (continuing): %s' % res.stderr)
	os.remove(patch_path)

def parse_worktree_list(porcelain_output):
	"""Parse `git worktree list --porcelain` into {short_branch_name: worktree_path}.
	Worktrees in detached-HEAD state (no `branch` line) are omitted."""
	worktrees = {}
	path = None
	for line in porcelain_output.splitlines():
		if line.startswith('worktree '):
			path = line[len('worktree '):].strip()
		elif line.startswith('branch ') and path is not None:
			ref = line[len('branch '):].strip()      # e.g. refs/heads/legacy_ci
			worktrees[ref.rsplit('/', 1)[-1]] = path
		elif line.strip() == '':
			path = None
	return worktrees

def list_worktrees():
	result = subprocess.run(['git', 'worktree', 'list', '--porcelain'],
		capture_output=True, text=True, check=True)
	return parse_worktree_list(result.stdout)

# --- Stub build imports for CoreWCF builds ---

STUB_IMPORT_PATHS = [
	'RiverSystem/Solutions/SDK.build.props',
	'RiverSystem/Solutions/SDK.build.targets',
	'RiverSystem/Solutions/NormalisePdbBuildRoot.targets',
]
STUB_CONTENT = '<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">\n</Project>\n'

def remove_stub_build_imports(root_path: str):
	"""Delete stubs we previously created under root_path.
	Content-checked, so a real eWater RiverSystem checkout is never touched."""
	for rel_path in STUB_IMPORT_PATHS:
		full_path = os.path.join(root_path, rel_path.replace('/', os.sep))
		if not os.path.isfile(full_path):
			continue
		try:
			with open(full_path) as f:
				if f.read() != STUB_CONTENT:
					continue
		except OSError as e:
			logger.warning('Could not read %s: %s' % (full_path, e))
			continue
		try:
			os.remove(full_path)
			logger.info("  Removed obsolete stub: %s" % full_path)
		except OSError as e:
			logger.warning('Could not remove %s: %s' % (full_path, e))

def ensure_stub_build_imports(solution_path: str):
	"""Create stub .props/.targets files if the eWater RiverSystem repo is not present.
	The master branch csproj files import from $(RootPath)RiverSystem/Solutions/,
	where RootPath is two levels up from the project directory (one above solution dir).

	Branches carrying Directory.Build.props import those files *conditionally*, guarded on
	Exists(SDK.build.props), and supply their own fallback settings when it is absent. A stub
	satisfies that probe and silently suppresses the fallback, so skip stubbing there -- and
	remove any stub an earlier run left behind, or the probe keeps succeeding."""
	solution_dir = os.path.dirname(os.path.abspath(solution_path))
	root_path = os.path.abspath(os.path.join(solution_dir, '..'))
	if os.path.exists(os.path.join(solution_dir, 'Directory.Build.props')):
		logger.info("  Directory.Build.props present; SDK.build stubs not required")
		remove_stub_build_imports(root_path)
		return
	for rel_path in STUB_IMPORT_PATHS:
		full_path = os.path.join(root_path, rel_path.replace('/', os.sep))
		if not os.path.exists(full_path):
			os.makedirs(os.path.dirname(full_path), exist_ok=True)
			with open(full_path, 'w') as f:
				f.write(STUB_CONTENT)
			logger.info("  Created stub: %s" % full_path)

# --- Build command helper ---

def build_command(branch_key: str, args, compilation_flags: str, solution: str) -> list:
	"""Return the build command as a list of arguments for subprocess.run."""
	if branch_key == 'corewcf':
		return [args.dotnet, 'build', compilation_flags,
			'/p:MSBuildWarningsAsMessages=MSB3277', solution]
	else:
		msbuild = args.msbuild.strip('"')
		return [msbuild, compilation_flags, solution]

# --- Build invocation + error extraction ---

def run_and_capture(cmd_args, cwd=None):
	"""Run a build command, streaming its combined stdout/stderr live to our stdout
	while also capturing every line. Returns (returncode, [output_lines]). Capturing
	lets us replay the relevant error diagnostics in the final results summary."""
	proc = subprocess.Popen(cmd_args, cwd=cwd, stdout=subprocess.PIPE,
		stderr=subprocess.STDOUT, text=True, bufsize=1)
	lines = []
	for line in proc.stdout:
		sys.stdout.write(line)
		lines.append(line.rstrip('\n'))
	proc.wait()
	return proc.returncode, lines

# Matches MSBuild/CSC diagnostics like 'CSC : error CS9057: ...' or
# 'Foo.csproj(12,5): error MSB3021: ...' (but not 'warning ...' or '1 Error(s)').
_BUILD_ERROR_RE = re.compile(r':\s+(?:error|fatal error)\s+[A-Za-z]{1,8}\d+', re.IGNORECASE)

def extract_build_errors(output_lines, max_lines=25):
	"""Pull compiler/MSBuild error diagnostics out of captured build output,
	de-duplicated and capped at max_lines. If no recognised diagnostic is found
	(e.g. a tool crash or non-standard failure), fall back to the last few non-empty
	lines so the summary still shows something useful."""
	errors = []
	seen = set()
	for line in output_lines:
		s = line.strip()
		if s and _BUILD_ERROR_RE.search(s) and s not in seen:
			seen.add(s)
			errors.append(s)
	if errors:
		return errors[:max_lines]
	tail = [l.strip() for l in output_lines if l.strip()]
	return tail[-max_lines:]

# --- Unsigned Source assemblies in an app's deps.json (CoreWCF builds) ---

# The Source GUI's own dependency manifest, in the main Source directory.
SOURCE_APP_DEPS = 'RiverSystem.Forms.deps.json'

def has_strong_name(path):
	"""Return True if the .NET assembly at `path` is strong named, False if it is not, and
	None if it is not a .NET assembly (native DLL, or not a PE file at all).

	Reads the CLI header's StrongNameSignature directory, which the compiler reserves whenever
	the assembly carries a public key (fully, delay or publicly signed)."""
	try:
		with open(path, 'rb') as f:
			data = f.read()
		if data[:2] != b'MZ':
			return None
		pe = struct.unpack_from('<I', data, 0x3c)[0]
		if data[pe:pe+4] != b'PE\0\0':
			return None
		num_sections = struct.unpack_from('<H', data, pe+6)[0]
		opt_size = struct.unpack_from('<H', data, pe+20)[0]
		opt = pe + 24
		dirs = opt + (96 if struct.unpack_from('<H', data, opt)[0] == 0x10b else 112)   # PE32 : PE32+
		if struct.unpack_from('<I', data, dirs-4)[0] <= 14:
			return None
		cli_rva = struct.unpack_from('<I', data, dirs + 14*8)[0]   # directory 14: CLI header
		if not cli_rva:
			return None
		sections = opt + opt_size
		for i in range(num_sections):
			virtual_size, virtual_address, raw_size, raw_pointer = struct.unpack_from('<IIII', data, sections + i*40 + 8)
			if virtual_address <= cli_rva < virtual_address + max(virtual_size, raw_size):
				cli = cli_rva - virtual_address + raw_pointer
				return struct.unpack_from('<II', data, cli + 32)[1] > 0   # StrongNameSignature size
		return None
	except (OSError, struct.error):
		return None

def deps_target(deps):
	"""The runtime target's library map from a parsed .deps.json."""
	return deps['targets'][deps['runtimeTarget']['name']]

def unsigned_source_packages(source_dir):
	"""File names of the unsigned NuGet-package assemblies Source ships, as listed in the
	Source GUI's deps.json. Empty if Source has no such manifest."""
	manifest = os.path.join(source_dir, SOURCE_APP_DEPS)
	if not os.path.isfile(manifest):
		return []
	with open(manifest, encoding='utf-8-sig') as f:
		deps = json.load(f)
	names = set()
	for key, library in deps_target(deps).items():
		if deps['libraries'].get(key, {}).get('type') != 'package':
			continue
		for asset in (library.get('runtime') or {}):
			name = os.path.basename(asset)
			if has_strong_name(os.path.join(source_dir, name)) is False:
				names.add(name)
	return sorted(names, key=str.lower)

def list_in_app_deps(deps_path, names):
	"""Add `names` as runtime assets of the app's own project entry in `deps_path`, skipping
	any file name the manifest already lists. Returns the names added."""
	with open(deps_path, encoding='utf-8-sig') as f:
		deps = json.load(f)
	target = deps_target(deps)
	app = os.path.basename(deps_path)[:-len('.deps.json')]
	app_key = next((k for k in target if k.split('/')[0] == app
		and deps['libraries'].get(k, {}).get('type') == 'project'), None)
	if app_key is None:
		logger.warning('No project entry for %s in %s; not listing Source assemblies' % (app, deps_path))
		return []
	listed = {os.path.basename(a).lower() for library in target.values() for a in (library.get('runtime') or {})}
	added = [n for n in names if n.lower() not in listed]
	if added:
		runtime = target[app_key].setdefault('runtime', {})
		for name in added:
			runtime[name] = {}
		with open(deps_path, 'w', encoding='utf-8') as f:
			json.dump(deps, f, indent=2)
	return added

def list_unsigned_source_assemblies(version_dest, source_dir):
	"""List Source's unsigned NuGet-package assemblies in the deps.json of each app (an .exe
	with a .deps.json) in `version_dest`, as the Source GUI's own deps.json does.

	A dependency listed in an app's deps.json is a trusted platform assembly, and .NET binds a
	reference to a strong-named assembly to an unsigned trusted platform assembly of the same
	name. It will not bind it to an unsigned copy loaded from elsewhere: that fails with "A
	strongly-named assembly is required" (0x80131044). This matters when a plugin was compiled
	against a signed build of a package that Source ships unsigned. The GUI loads such a plugin;
	an app that only loads Source's assemblies from the Source directory does not.

	Only the manifest changes: the files are not copied. Where Source's files sit beside the app
	(as when veneer-py stages Source and Veneer together), the host finds them. Elsewhere the host
	skips the missing entries and the app behaves as before."""
	names = unsigned_source_packages(source_dir)
	if not names:
		return
	for deps_path in glob(os.path.join(version_dest, '*.deps.json')):
		if not os.path.isfile(deps_path[:-len('.deps.json')] + '.exe'):
			continue
		added = list_in_app_deps(deps_path, names)
		if added:
			logger.info('Listed %d unsigned Source assemblies in %s: %s' % (
				len(added), os.path.basename(deps_path), ', '.join(added)))

# --- Per-version build/harvest ---

def build_version(branch_key, fullpath, version, custom, solution, effective_refpath,
		effective_source, destination, worktree, extra_refs, args, always_keep=()):
	"""Stage references, build, and harvest one Source version inside `worktree`.
	Returns the build process returncode."""
	is_custom = True if hasattr(custom, '__len__') else custom

	logger.info("\n*** COMPILING AGAINST %s [%s] ***" % (version, branch_key.upper()))
	if os.path.exists(effective_refpath):
		logger.info("Removing references from %s" % effective_refpath)
		clear_directory(effective_refpath)
	if os.path.exists(effective_source):
		logger.info("Removing previous build from %s" % effective_source)
		clear_directory(effective_source)
	# Clean obj directories to remove stale NuGet-generated targets
	# (e.g. master branch targets leaking into legacy_ci builds)
	for obj_dir in glob(os.path.join(worktree, '*', 'obj')):
		if os.path.isdir(obj_dir):
			logger.info("Removing stale obj directory %s" % obj_dir)
			rmtree(obj_dir)

	logger.info('Copying main references')
	main_ref_dir = os.path.join(fullpath, args.reference_subdir) if args.reference_subdir else fullpath
	references = copy_references(main_ref_dir, effective_refpath)

	logger.info('Copying plugin references')
	# Source's own plugins (incl. engine*.dll) live in the MAIN reference dir's Plugins
	# subdir: <dir>/Plugins for installed Source, <dir>/Source/Plugins for the binaries
	# layout (where --reference-subdir=Source). Stage those. If a *sibling* <dir>/Plugins
	# also exists and differs (binaries repos add extra custom plugins there), stage it too
	# so we don't drop them. The primary (Source) plugins are copied last so they win any
	# name collision.
	plugin_dest = os.path.join(effective_refpath, 'Plugins')
	primary_plugins = os.path.join(main_ref_dir, 'Plugins')
	sibling_plugins = os.path.join(fullpath, 'Plugins')
	plugin_sources = []
	if os.path.isdir(sibling_plugins) and os.path.normpath(sibling_plugins) != os.path.normpath(primary_plugins):
		plugin_sources.append(sibling_plugins)
	if os.path.isdir(primary_plugins):
		plugin_sources.append(primary_plugins)
	for pdir in plugin_sources:
		references += copy_references(pdir, plugin_dest, min_files=0)
	for extra_ref in extra_refs:
		full_ref_path = os.path.join(extra_ref, 'Compiled', version)
		logger.info('Copying reference output from ' + full_ref_path)
		references += copy_references(full_ref_path, effective_refpath)
	logger.info(f'Copied {len(references)} references')

	flags = []
	effective_version = None
	if is_custom:
		flags = ['LOCAL_CODE', version]
		if hasattr(custom, '__len__'):
			effective_version = custom.split('.')

	if effective_version or not is_custom:
		if effective_version:
			version_components = effective_version
		else:
			version_components = parse_version_string(version, args.source_dir_prefix).split('.')
		if valid_version(version_components):
			flags = ['V' + '_'.join(version_components[0:n+1]) for n in range(len(version_components))]
			before_flag = 'BEFORE_V'
			for (ix, vc) in enumerate(version_components[:3]):
				vc_num = int(vc)
				flags += [before_flag + str(num) for num in range(vc_num+1, MAX_VERSION[ix])]
				before_flag += vc + '_'
		else:
			logger.info('Skipping BEFORE_V flags for non-numeric %s' % version)
	for f in flags:
		logger.info('Defining custom compilation constant: %s' % f)

	# Actual build!
	compilation_flags = '/p:DefineConstants=%s' % ('%3B'.join(flags))
	cmd_args = build_command(branch_key, args, compilation_flags, solution)
	logger.info(subprocess.list2cmdline(cmd_args))
	returncode, output_lines = run_and_capture(cmd_args, cwd=worktree)
	build_errors = extract_build_errors(output_lines) if returncode != 0 else []

	if returncode == 0:
		version_dest = destination + os.path.sep + version
		if not os.path.exists(version_dest):
			os.makedirs(version_dest)

		if args.keep:
			copy_references(effective_refpath, version_dest)

		# For CoreWCF builds, use size-aware filtering: the .NET 8 SDK copies
		# all referenced assemblies to the output, including Source DLLs. We skip
		# files identical to Source references (same name AND size) but keep files
		# where Veneer needs a different version than Source ships.
		ref_sizes = build_reference_sizes(references, effective_refpath, always_keep) if branch_key == 'corewcf' else {}

		# Subfolders of the output are compared with Source's own folders: the main
		# reference dir and, where the references came from a subdir of it, its parent
		# (whose Plugins folder was staged above).
		reference_roots = [main_ref_dir]
		if os.path.normpath(fullpath) != os.path.normpath(main_ref_dir):
			reference_roots.append(fullpath)

		harvest_artifacts(effective_source, version_dest, references, ref_sizes,
				reference_roots, always_keep, keep=args.keep)

		# CoreWCF builds produce a nested Veneer/ subdirectory for VeneerCmd output.
		# Flatten it by merging its contents into the top-level destination so the
		# deployment structure matches the legacy WCF layout.
		if branch_key == 'corewcf':
			flatten_subdirectory(version_dest, 'Veneer', ref_sizes=ref_sizes,
					reference_roots=() if args.keep else reference_roots,
					always_keep=always_keep)
			list_unsigned_source_assemblies(version_dest, main_ref_dir)

		if custom and args.copy_to_source:
			for artifact in [fn for fn in glob(effective_source + os.path.sep + "*")]:
				copyfile(artifact, os.path.join(fullpath, os.path.basename(artifact)))

	return returncode, build_errors

# --- Results summary ---

def report_results(results, build_failures, fails_fn=LAST_FAILS_FN):
	"""Log the per-version results and return the process exit code: 1 if any
	version failed, else 0, so CI can fail the run. Failures are recorded in
	fails_fn for the next run to retry first; a run with no failures removes it,
	so a retry pass that fixes everything leaves no stale list behind."""
	failures = sorted([k for (k, v) in results.items() if v != 0])
	successes = sorted([k for (k, v) in results.items() if v == 0])
	logger.info("\n*** RESULTS ***")
	logger.info("%d successful builds out of %d versions" % (len(successes), len(results)))
	if not failures:
		if os.path.exists(fails_fn):
			os.remove(fails_fn)
		return 0
	logger.info("FAILED TO BUILD AGAINST %d VERSIONS" % (len(failures)))
	logger.info("\n".join(failures))
	with open(fails_fn, 'w') as f:
		f.write('\n'.join(failures))
	logger.info("\n*** FAILURE DETAILS ***")
	for v in failures:
		excerpt = build_failures.get(v)
		logger.info("--- %s ---" % v)
		if excerpt:
			for line in excerpt:
				logger.info("    %s" % line)
		else:
			logger.info("    (no error lines captured; see full build log above)")
	return 1

def main():
	logging.basicConfig(level=logging.INFO, format='%(asctime)s - %(levelname)s - %(message)s')
	parser = argparse.ArgumentParser(formatter_class=argparse.ArgumentDefaultsHelpFormatter)
	parser.description = """\nCompile a Plugin solution against all installed versions of Source
\nCreated by Joel Rahman (joel@flowmatters.com.au).
\nLatest version is at https://gist.github.com/flowmatters/7000491"""

	parser.add_argument('--destination','-d',
		      help="Specify destination directory for compiled assemblies. Sub-directories will be created for each Source version.",
		      default='.\\Compiled')
	parser.add_argument('--source','-s',
			  help="Specify the folder that the Projects, in the Solution will compile to.",
			  default='.\\..\\Output\\Plugins\\CommunityPlugins')
	parser.add_argument('--always-keep',
			  help="Comma-separated glob patterns (matched against the file name, case "
			       "insensitively) that are always harvested into the destination, even "
			       "when Source ships an identical copy. Use for runtime files the plugin "
			       "must carry beside its own executable, such as native libraries the OS "
			       "loader will only find in the application directory.",
			  default='')
	parser.add_argument('--corewcf-source',
			  help="Overrides --source for CoreWCF builds only, for branches whose output "
			       "directory differs from the WCF branch. Empty = use --source.",
			  default='')
	parser.add_argument('--ewater','-e',
			  help="Specify the base installation folder for all versions of eWater Source",
			  default='C:\\Program Files\\eWater')
	parser.add_argument('--msbuild','-m',
			  help="Specify path to the msbuild.exe",
			  default='"C:\\Program Files\\Microsoft Visual Studio\\2022\\Community\\MSBuild\\Current\\Bin\\MsBuild.exe"')
			  #C:\\Program Files (x86)\\MSBuild\\14.0\\Bin\\MsBuild.exe"')
	parser.add_argument("--refpath","-r",
		      help="Specify path to place references",
		      default="References")
	parser.add_argument('--source-dir-prefix',
		      help='Prefix of version directories under --ewater (also used to derive the version string and .ignore globs). Default matches installed Source; pass e.g. "BinSource" for a binaries-repo layout.',
		      default='Source ')
	parser.add_argument('--reference-subdir', default='',
		help='Subdirectory inside each version dir holding the main Source DLLs. Empty = flat (installed layout); pass e.g. "Source" for a binaries-repo layout.')
	parser.add_argument('--fail','-f',help="Fail fast: Stop after first failure",action='store_true',default=False)
	parser.add_argument('--only', action='append', default=[], metavar='GLOB',
			  help='Build only the versions whose short name matches GLOB (repeatable, e.g. --only Veneer_for_Source_6.10.0). '
			       'Leaves that version\'s references staged in --refpath, so dotnet build/test work directly afterwards.')
	parser.add_argument('--keep','-k',help='Keep references in output directory',action='store_true',default=False)
	parser.add_argument('--copy_to_source','-c',help='Copy outputs to Source directory WHEN COMPILING AGAINST CUSTOM VERSION OF SOURCE',action='store_true',default=False)
	parser.add_argument('--wcf-branch',help='Git branch for WCF (legacy) builds',default='legacy_ci')
	parser.add_argument('--corewcf-branch',help='Git branch for CoreWCF (.NET 8) builds',default='master')
	parser.add_argument('--corewcf-min-version',help='Minimum Source version for CoreWCF (major.minor)',default='6.0')
	parser.add_argument('--dotnet',help='Path to dotnet CLI for CoreWCF builds',default='dotnet')
	parser.add_argument('--dry-run', action='store_true', default=False,
		help='Print the resolved build plan (branch groups, worktrees, commands) and exit without building.')
	parser.add_argument('--keep-temp-worktrees', action='store_true', default=False,
		help='Do not remove temporary worktrees after building (debugging).')
	parser.add_argument('solution',help="Path to Solution (.sln) file")

	args = parser.parse_args()

	# Parse corewcf-min-version into tuple
	corewcf_min_parts = args.corewcf_min_version.split('.')
	corewcf_min_version = (int(corewcf_min_parts[0]), int(corewcf_min_parts[1]))

	if os.path.exists(LAST_FAILS_FN):
		fails_previous_run = open(LAST_FAILS_FN,'r').read().splitlines()
		os.remove(LAST_FAILS_FN)
		logger.info('Will run %d previous failed compiles first'%len(fails_previous_run))
		logger.info(LAST_FAILS_FN)
	else:
		logger.info('No record of previous fails. Will run in order found')
		fails_previous_run = []

	#if 'Veneer' in args.solution:
	#	args.source = '.'+args.source
	logger.info('Expect compiled assemblies in %s (%s)'%(args.source,os.path.abspath(args.source)))
	if args.corewcf_source:
		logger.info('  CoreWCF builds instead compile to %s (%s)'%(args.corewcf_source,os.path.abspath(args.corewcf_source)))
	always_keep = [p.strip() for p in args.always_keep.split(',') if p.strip()]
	if always_keep:
		logger.info('Always harvesting, even when Source has an identical copy: %s' % ', '.join(always_keep))
	all_versions = discover_versions(args.ewater, args.source_dir_prefix)
	logger.info("*** FOUND %d INSTALLED VERSIONS OF SOURCE" % (len(all_versions)))
	logger.info("\n".join(all_versions))

	ignore_fn = args.solution + ".ignore"
	ignored = []
	if os.path.exists(ignore_fn):
		ignore_patterns = open(args.solution + ".ignore").readlines()
		for ip in ignore_patterns:
			ignored += glob(os.path.join(args.ewater, args.source_dir_prefix + ip.strip()))
		ignored = sorted(set(ignored))
		logger.info("*** IGNORING %d VERSIONS ***" % (len(ignored)))
		logger.info("\n".join(ignored))

	include_fn = args.solution + ".include"
	include_patterns = []
	if os.path.exists(include_fn):
		include_patterns = [tuple(l.strip().split(',')) for l in open(include_fn).readlines() if len(l) and not l.startswith('#')]
		logger.info("*** INCLUDING %d EXTRA DIRECTORIES ***" % (len(include_patterns)))
		logger.info("\n".join([patt[1] + '('+patt[0]+')' for patt in include_patterns]))
		include_patterns = [get_custom(include_pattern) for include_pattern in include_patterns]

	versions_to_compile = sorted(set(all_versions) - set(ignored))
	versions_to_compile = unique_versions(versions_to_compile, 3, args.source_dir_prefix)

	shortnames = [os.path.basename(v) for v in versions_to_compile]
	version_info = list(zip(versions_to_compile,shortnames,[False]*len(versions_to_compile)))
	version_info += include_patterns

	if args.only:
		version_info = select_versions(version_info, args.only)
		logger.info("*** --only SELECTED %d VERSION(S) ***" % len(version_info))
		logger.info("\n".join(v[1] for v in version_info))
		if not version_info:
			logger.error("No Source version matches --only %s" % ' '.join(args.only))
			raise SystemExit(1)

	previous_fails = [v for v in version_info if v[1] in fails_previous_run]
	previous_success = [v for v in version_info if not v[1] in fails_previous_run]
	version_info = previous_fails + previous_success

	logger.info("*** COMPILING AGAINST %d VERSIONS ***" % (len(version_info)))
	logger.info("\n".join([t[1] for t in version_info]))

	refs_fn = args.solution + '.refs'
	extra_refs = []
	if os.path.exists(refs_fn):
		extra_refs = open(refs_fn).readlines()

	# --- Group versions by branch ---
	worktrees = list_worktrees()
	current_branch = get_current_branch()
	branch_names = {'wcf': args.wcf_branch, 'corewcf': args.corewcf_branch}
	branch_groups = group_versions_by_branch(version_info, corewcf_min_version, args.source_dir_prefix)
	plan = compute_build_plan(branch_groups, branch_names, worktrees, current_branch)

	for g in plan:
		loc = g['worktree_path'] or '(temp worktree to be created)'
		logger.info('Group %s -> branch %s in %s: %d version(s)' % (
			g['branch_key'].upper(), g['target_branch'], loc, len(g['versions'])))
	if args.dry_run:
		logger.info('--dry-run: not building.')
		return

	destination = os.path.abspath(args.destination)   # shared harvest tree
	results = {}
	build_failures = {}   # version -> extracted error excerpt (for the end-of-run replay)
	for g in plan:
		wt = g['worktree_path']
		created_temp = False
		if g['is_temp']:
			wt = make_temp_worktree(g['target_branch'])
			created_temp = True
		try:
			if created_temp:
				# temp worktrees start clean from origin/<branch>; carry the orchestrator tree's
				# dirty diff. Reused worktrees already contain the user's working changes.
				carry_dirty_changes(wt)
			solution = resolve_in_worktree(wt, args.solution)
			effective_refpath = resolve_in_worktree(wt, args.refpath)
			# The CoreWCF and WCF branches can compile to different output directories.
			branch_source = args.corewcf_source if (g['branch_key'] == 'corewcf' and args.corewcf_source) else args.source
			effective_source = resolve_in_worktree(wt, branch_source)
			if g['branch_key'] == 'corewcf':
				ensure_stub_build_imports(solution)
				for pkgs in glob(os.path.join(wt, '*', 'Packages')):
					if os.path.isdir(pkgs): rmtree(pkgs)
			for (fullpath, version, custom) in g['versions']:
				returncode, build_errors = build_version(
					g['branch_key'], fullpath, version, custom,
					solution, effective_refpath, effective_source, destination, wt,
					extra_refs, args, always_keep)
				results[version] = returncode
				if returncode != 0:
					build_failures[version] = build_errors
				if returncode != 0 and args.fail:
					break
		finally:
			if created_temp and not args.keep_temp_worktrees:
				subprocess.run(['git', 'worktree', 'remove', '--force', wt])

	return report_results(results, build_failures)

if __name__ == '__main__':
	sys.exit(main())
