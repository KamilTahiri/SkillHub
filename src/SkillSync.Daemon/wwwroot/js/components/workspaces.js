import { api } from '../api.js';
import { Latest, skillKey } from '../state.js';
import { icon } from '../icons.js';
import { h, button, heading, field, modal, busy, notify, errorText, confirmAction, copy, fill, relativeTime } from '../ui.js';
import { applyScope } from './libraryHealth.js';
import { appearanceFor, skillBadge } from '../skillBadge.js';

/**
 * Projects: give a repository its own skill set. SkillHub writes the chosen skills into the project's
 * .claude/skills, .agents/skills, .gemini/skills and .cursor/rules folders (plus .github/skills, .windsurf/skills, .clinerules
 * or .roo/rules when chosen) and keeps them current.
 */
export function createWorkspaces(root, app) {
  const jobs = new Latest();
  let data = { workspaces: [], targets: [] };
  let selectedId = null;
  const body = h('div', { class: 'stack' });
  const add = button([icon('plus'), 'Add project'], () => addProject(), 'primary');
  root.append(heading('Projects', h('div', { class: 'actions' }, add), [
    h('p', { class: 'muted' }, 'Give a project folder its own set of skills. SkillHub copies them into the project’s AI folders, so everyone who opens the repository gets them.'),
    h('p', { class: 'muted', 'data-umbrella-note': '' }, 'Tip: for a folder that groups several projects (such as Roblox Games), add the umbrella folder once and turn on ' +
      'Umbrella folder: SkillHub then writes the skills into each project inside it, so IDE tools that stop at a project’s own .git still see them.')]),
  body);

  async function load(focusId) {
    const job = jobs.begin();
    if (!data.workspaces.length) body.replaceChildren(h('p', { role: 'status' }, 'Loading projects…'));
    try {
      const next = await api.workspaces(job.signal);
      if (!job.current()) return;
      data = next;
      if (focusId) selectedId = focusId;
      if (!data.workspaces.some(item => item.id === selectedId)) selectedId = data.workspaces[0]?.id ?? null;
      render();
    } catch (error) {
      if (job.current()) body.replaceChildren(errorText(error.message), button('Retry', () => load()));
    }
  }

  function render() {
    // The empty state has its own button, so the header one would be a duplicate.
    add.hidden = !data.workspaces.length;
    if (!data.workspaces.length) {
      body.replaceChildren(h('div', { class: 'empty workspaces-empty' }, icon('library'),
        h('h2', {}, 'No projects yet'),
        h('p', { class: 'muted' }, 'Add a project folder, choose the skills it needs, and SkillHub writes them into ' +
          '.claude/skills, .agents/skills, .gemini/skills and .cursor/rules inside that project (.github/skills and others are optional). ' +
          'Niche packs work best as Project-only skills: they stay out of your other chats and appear only here.'),
        button([icon('plus'), 'Add your first project'], () => addProject(), 'primary')));
      return;
    }
    const list = h('nav', { class: 'workspace-list', 'aria-label': 'Projects' }, data.workspaces.map(item =>
      h('button', { type: 'button', class: 'workspace-tab', 'aria-pressed': String(item.id === selectedId), 'data-workspace': item.id,
        onclick: () => { selectedId = item.id; render(); } },
        h('strong', {}, item.name),
        h('small', { class: 'muted' }, item.skills.length + (item.skills.length === 1 ? ' skill' : ' skills') +
          (item.umbrella ? ' · umbrella, ' + (item.children?.length ?? 0) + (item.children?.length === 1 ? ' folder' : ' folders') : '') +
          (item.issues.length ? ' · needs attention' : '')))));
    const current = data.workspaces.find(item => item.id === selectedId);
    body.replaceChildren(h('div', { class: 'workspace-layout' }, list, current ? detail(current) : null));
  }

  function detail(workspace) {
    const feedback = h('div', { role: 'status' });
    const library = app.snapshot.skills.filter(skill => skill.source_category !== 'system' || skill.name === '00-skillhub-bootstrap')
      .sort((a, b) => (a.title || a.name).localeCompare(b.title || b.name));
    const chosen = new Set(workspace.skills);
    const targets = new Set(workspace.targets);
    let keepLocal = workspace.keep_local !== false;
    let umbrella = workspace.umbrella === true;
    const isGlobal = skill => (skill.always_loaded_tokens ?? 0) > 0;
    const saved = new Set(workspace.skills);
    const search = h('input', { class: 'input', type: 'search', placeholder: 'Search the library', 'aria-label': 'Search skills to add to ' + workspace.name });
    const scopeFilter = h('select', { class: 'select', 'aria-label': 'Filter by scope', 'data-scope-filter': '' },
      [['', 'Any scope'], ['project', 'Project-only'], ['off', 'Off'], ['global', 'Global'], ['template', 'Built-in templates']]
        .map(([value, label]) => h('option', { value }, label)));
    const count = h('span', { class: 'muted workspace-count' });
    const activeList = h('ul', { class: 'workspace-skills workspace-active', 'data-active-skills': '' });
    const availableList = h('ul', { class: 'workspace-skills workspace-available', 'data-available-skills': '' });
    const availableCount = h('span', { class: 'muted' });
    // Skills an umbrella above this folder already writes here: shown for context, managed on the umbrella.
    const fromUmbrella = (workspace.shared_with ?? []).filter(item => item.relation === 'umbrella');
    const subprojects = (workspace.shared_with ?? []).filter(item => item.relation === 'subfolder_project');
    const dirty = () => {
      const changed = [...chosen].sort().join() !== [...workspace.skills].sort().join() || [...targets].sort().join() !== [...workspace.targets].sort().join() ||
        keepLocal !== (workspace.keep_local !== false) || umbrella !== (workspace.umbrella === true);
      save.disabled = !changed;
      bulk?.refresh();
      const pending = [...chosen].filter(key => !saved.has(key)).length + [...saved].filter(key => !chosen.has(key)).length;
      count.textContent = chosen.size + (chosen.size === 1 ? ' skill' : ' skills') +
        (pending ? ' · ' + pending + (pending === 1 ? ' unsaved change' : ' unsaved changes') : '');
    };
    const scopeOf = skill => skill.is_catalog_only ? 'template' : skill.scope ?? 'global';
    const SCOPE_TEXT = { global: 'Global', project: 'Project-only', off: 'Off', template: 'Built-in template' };
    const SCOPE_TITLE = {
      global: 'Already synced to every AI tool’s global folder and loaded in every chat. Adding it here duplicates it.',
      project: 'Only written into projects that choose it. Costs nothing in other chats.',
      off: 'Turned off: SkillHub does not write it anywhere until it is set to Project-only or Global.',
      template: 'A built-in starter. Adding it here writes a copy into this project only.'
    };
    const scopeChip = skill => h('span', { class: 'scope-badge', 'data-scope': scopeOf(skill), title: SCOPE_TITLE[scopeOf(skill)] }, SCOPE_TEXT[scopeOf(skill)]);
    const toggle = (key, on) => { if (on) chosen.add(key); else chosen.delete(key); renderSkills(); dirty(); };
    function skillRow(skill, active) {
      const key = skillKey(skill);
      const isNew = active && chosen.has(key) && !saved.has(key);
      const leaving = active && !chosen.has(key);
      return h('li', { class: 'workspace-row' + (leaving ? ' is-leaving' : ''), 'data-row-skill': key },
        h('label', { class: 'workspace-skill' },
          h('input', { type: 'checkbox', checked: chosen.has(key), 'data-skill': key, onchange: event => toggle(key, event.target.checked) }),
          skillBadge(skill, appearanceFor(skill, app.snapshot.appearance), { className: 'small' }),
          h('span', { class: 'workspace-skill-text' }, h('strong', {}, skill.title || skill.name,
            skill.is_catalog_only && h('small', { class: 'muted' }, ' · ' + (skill.origin_provider || 'Built-in'))),
            h('small', { class: 'muted' }, skill.description ?? ''))),
        h('div', { class: 'workspace-row-meta' }, scopeChip(skill),
          isNew && h('span', { class: 'state-badge', 'data-state': 'new' }, 'New · Save & sync to apply'),
          leaving && h('span', { class: 'state-badge', 'data-state': 'leaving' }, 'Will be removed'),
          active && flags(skill),
          active && !leaving && button([icon('close'), 'Remove'], () => toggle(key, false), 'small quiet workspace-remove',
            { 'aria-label': 'Remove ' + (skill.title || skill.name) + ' from ' + workspace.name, 'data-remove-skill': key }),
          leaving && button('Keep', () => toggle(key, true), 'small quiet', { 'data-keep-skill': key }),
          !active && button([icon('plus'), 'Add'], () => toggle(key, true), 'small workspace-add-button',
            { 'aria-label': 'Add ' + (skill.title || skill.name) + ' to ' + workspace.name, 'data-add-skill': key })));
    }
    function renderSkills() {
      const byKey = new Map(library.map(skill => [skillKey(skill), skill]));
      const activeKeys = [...new Set([...saved, ...chosen])];
      const active = activeKeys.map(key => byKey.get(key)).filter(Boolean)
        .sort((a, b) => (a.title || a.name).localeCompare(b.title || b.name));
      const inherited = fromUmbrella.flatMap(parent => parent.skills.filter(key => !chosen.has(key)).map(key => ({ key, parent, skill: byKey.get(key) })));
      activeList.replaceChildren(
        ...active.map(skill => skillRow(skill, true)),
        ...workspace.missing_skills.map(missing => h('li', { class: 'warning' }, missing + ' is no longer in your library.')),
        ...inherited.map(({ key, parent, skill }) => h('li', { class: 'workspace-row is-inherited', 'data-inherited-skill': key },
          h('div', { class: 'workspace-skill' }, h('span', { class: 'inherited-mark', 'aria-hidden': 'true' }, icon('projects')),
            skill ? skillBadge(skill, appearanceFor(skill, app.snapshot.appearance), { className: 'small' }) : h('span'),
            h('span', { class: 'workspace-skill-text' }, h('strong', {}, skill?.title || key), h('small', { class: 'muted' }, skill?.description ?? ''))),
          h('div', { class: 'workspace-row-meta' }, h('span', { class: 'state-badge', 'data-state': 'inherited',
            title: 'Written into this folder by the umbrella project ' + parent.name + '. Change it there.' }, 'From umbrella · ' + parent.name)))));
      if (!activeList.children.length) activeList.append(h('li', { class: 'workspace-empty-note muted' },
        'No skills in this project yet. Add some below, by name or a whole tag or source at once.'));
      const query = search.value.trim().toLowerCase();
      const wanted = scopeFilter.value;
      const order = { project: 0, off: 1, template: 2, global: 3 };
      const rest = library.filter(skill => !activeKeys.includes(skillKey(skill)));
      const visible = rest.filter(skill => (!wanted || scopeOf(skill) === wanted) &&
        (!query || (skill.title + ' ' + skill.name + ' ' + (skill.description ?? '') + ' ' + (skill.tags ?? []).join(' ')).toLowerCase().includes(query)))
        .sort((a, b) => order[scopeOf(a)] - order[scopeOf(b)] || (a.title || a.name).localeCompare(b.title || b.name));
      availableList.replaceChildren(...visible.map(skill => skillRow(skill, false)));
      if (!visible.length) availableList.append(h('li', { class: 'workspace-empty-note muted' }, rest.length ? 'No skills match this search.' : 'Every library skill is already in this project.'));
      availableCount.textContent = '(' + rest.length + ' in the library)';
    }
    // A skill chosen here that is also synced globally reaches the tools twice; offer the one-click fix.
    function flags(skill) {
      const key = skillKey(skill);
      const redundant = chosen.has(key) && !skill.is_catalog_only && isGlobal(skill);
      const off = chosen.has(key) && skill.scope === 'off';
      if (!redundant && !off) return null;
      return h('div', { class: 'workspace-skill-flags' },
        redundant && h('span', { class: 'redundant-badge', 'data-redundant': skill.name,
          title: 'Also synced to the tools\u2019 global folders: the AI sees it twice and pays its description tokens in every chat.' }, 'Also global \u2014 redundant here'),
        redundant && button('Switch to Project-only', event => busy(event.currentTarget, async () => {
          await applyScope(app, { names: [skill.name] }, 'project');
          await load(workspace.id);
        }), 'small', { 'data-make-project-only': skill.name }),
        off && h('span', { class: 'redundant-badge' }, 'Off \u2014 not written'),
        off && button('Set to Project-only', event => busy(event.currentTarget, async () => {
          await applyScope(app, { names: [skill.name] }, 'project');
          await load(workspace.id);
        }), 'small'));
    }
    search.addEventListener('input', renderSkills);
    scopeFilter.addEventListener('change', renderSkills);
    renderSkills();
    const bulk = bulkPicker(library, chosen, () => { renderSkills(); dirty(); });
    const targetBoxes = h('div', { class: 'workspace-targets', role: 'group', 'aria-label': 'Project folders to write' },
      data.targets.map(target => h('label', { class: 'chip-toggle' },
        h('input', { type: 'checkbox', checked: targets.has(target.id), 'data-target': target.id,
          onchange: event => { if (event.target.checked) targets.add(target.id); else targets.delete(target.id); dirty(); } }),
        target.label, target.experimental && h('span', { class: 'tier-badge-inline', title: 'Experimental: documented path, not yet verified against an installed copy' }, ' · experimental'))));
    const redundantAll = library.filter(skill => (workspace.also_global ?? []).includes(skillKey(skill)) && !skill.is_catalog_only);
    const fixAll = redundantAll.length > 1 && button('Switch all ' + redundantAll.length + ' to Project-only', event => busy(event.currentTarget, async () => {
      await applyScope(app, { names: redundantAll.map(skill => skill.name) }, 'project');
      await load(workspace.id);
    }), 'small primary', { 'data-fix-all-redundant': '' });
    const keepLocalBox = h('input', { type: 'checkbox', checked: keepLocal, disabled: !workspace.git_repo, 'data-keep-local': '',
      onchange: event => { keepLocal = event.target.checked; dirty(); } });
    const save = button([icon('check'), 'Save & sync project'], () => busy(save, async () => {
      const next = await api.updateWorkspace(workspace.id, { skills: [...chosen], targets: [...targets], keep_local: keepLocal, umbrella });
      notify('Synced ' + next.skills.length + (next.skills.length === 1 ? ' skill' : ' skills') + ' to ' + next.name + '.', { tone: 'success' });
      await load(workspace.id);
      // Library cards name the projects that use each Project-only skill.
      app.refresh?.();
    }, error => feedback.replaceChildren(errorText(error.message))), 'primary');
    const sync = button([icon('sync'), 'Sync now'], () => busy(sync, async () => {
      await api.syncWorkspace(workspace.id);
      await load(workspace.id);
      notify('Project files are up to date.');
    }, error => feedback.replaceChildren(errorText(error.message))));
    const remove = button('Remove project', async () => {
      const deleteFiles = await confirmAction('Remove ' + workspace.name,
        'Stop managing this project? SkillHub will delete the unedited skill files it wrote there. Files you edited in the project stay.', 'Remove project');
      if (!deleteFiles) return;
      busy(remove, async () => {
        const result = await api.removeWorkspace(workspace.id, true);
        notify('Removed ' + workspace.name + (result.kept?.length ? '. ' + result.kept.length + ' edited files were kept.' : '.'));
        selectedId = null;
        await load();
      }, error => feedback.replaceChildren(errorText(error.message)));
    }, 'quiet danger');
    // The rest of the library, searchable, with each skill's scope so a Global skill is not attached twice by accident.
    const addSection = h('details', { class: 'settings-group workspace-add', 'data-add-skills': '' },
      h('summary', {}, h('span', { class: 'workspace-add-title' }, 'Add skills to this project'), ' ', availableCount),
      h('div', { class: 'stack' }, bulk?.node ?? '',
        h('div', { class: 'workspace-add-filters' }, search, scopeFilter),
        h('small', { class: 'field-help' }, 'Project-only skills are listed first. Global skills already reach every chat, so adding them here duplicates them.'),
        availableList));
    addSection.open = workspace.skills.length === 0;
    dirty();
    return h('section', { class: 'workspace-detail', 'aria-label': workspace.name },
      h('header', { class: 'workspace-head' },
        h('div', {}, h('h2', {}, workspace.name),
          h('p', { class: 'path muted' }, workspace.path, ' ', button([icon('copy')], () => copy(workspace.path), 'small icon-only quiet', { 'aria-label': 'Copy project path', title: 'Copy path' })),
          h('p', { class: 'muted' }, workspace.exists ? workspace.file_count + ' files written · ' +
            (workspace.last_synced_at ? 'synced ' + relativeTime(workspace.last_synced_at) : 'not synced yet') : 'The folder was not found.')),
        h('div', { class: 'actions' }, sync, remove)),
      workspace.issues.length > 0 && h('div', { class: 'workspace-issues' }, h('strong', {}, 'Needs attention'),
        h('ul', {}, workspace.issues.map(issue => h('li', {}, h('code', { class: 'path' }, issue.path), ' — ', issue.problem)))),
      redundantAll.length > 0 && h('div', { class: 'workspace-issues', 'data-redundant-summary': '' },
        h('strong', {}, redundantAll.length + (redundantAll.length === 1 ? ' skill is' : ' skills are') + ' also synced globally'),
        h('p', { class: 'muted' }, 'The AI tools load them from your global folders and from this project. Make them Project-only so they appear only in projects that choose them.'),
        fixAll || ''),
      layoutGroup(workspace, value => { umbrella = value; dirty(); }),
      h('div', { class: 'settings-group' }, h('h3', {}, 'Write skills to'), targetBoxes,
        h('small', { class: 'field-help' }, 'Claude, Codex/Antigravity, Gemini and Cursor are written by default. Copilot, Windsurf, Cline and Roo Code are experimental and opt-in; Cline and Roo Code load every rule into every task.')),
      h('div', { class: 'settings-group' }, h('h3', {}, 'Git'),
        h('label', { class: 'checkbox-row' }, keepLocalBox, ' Keep local (add generated skill folders to .git/info/exclude)'),
        h('small', { class: 'field-help' }, workspace.git_repo
          ? (workspace.umbrella ? 'On: each subfolder that is a Git repository lists the generated folders in its own .git/info/exclude. ' : 'On: the generated folders stay out of git status and commits, which suits solo work. ') +
            'Off: commit them so everyone who clones the repository gets the skills.'
          : 'This folder is not a Git repository, so there is nothing to exclude.')),
      h('div', { class: 'settings-group workspace-skill-group', 'data-active-group': '' },
        h('div', { class: 'spread' }, h('h3', {}, 'Active in this project'), count),
        subprojects.length > 0 && h('p', { class: 'field-help', 'data-subprojects': '' }, subprojects.map(item => item.name).join(', ') +
          (subprojects.length === 1 ? ' is' : ' are') + ' also registered as ' + (subprojects.length === 1 ? 'a project' : 'projects') +
          ' inside this umbrella. Their own skills merge with these in that folder; neither removes the other\u2019s copies.'),
        activeList),
      addSection,
      h('footer', { class: 'workspace-foot' }, feedback, save,
        h('small', { class: 'field-help' }, 'Edit skills in SkillHub; project copies update automatically. Copies edited inside the project are never overwritten.')));
  }

  /**
   * "Add by tag / source": attach (or detach) every library skill with a tag or from one source pack in one click.
   * It edits the selection only; Save & sync writes it, like ticking the boxes one by one. Matches the server's tag/source
   * selection (set_project_skills): managed skills only, never catalog entries or SkillHub's own system skills.
   */
  function bulkPicker(library, chosen, onChange) {
    const groups = packGroups(library);
    if (!groups.tags.length && !groups.sources.length) return null;
    const all = [...groups.tags, ...groups.sources];
    const option = group => h('option', { value: group.id }, group.label + ' · ' + group.keys.length + (group.keys.length === 1 ? ' skill' : ' skills'));
    const select = h('select', { class: 'select', 'aria-label': 'Choose a tag or source', 'data-bulk-select': '' },
      h('option', { value: '' }, 'Choose a tag or source…'),
      groups.tags.length > 0 && h('optgroup', { label: 'Tags' }, groups.tags.map(option)),
      groups.sources.length > 0 && h('optgroup', { label: 'Sources' }, groups.sources.map(option)));
    const status = h('small', { class: 'muted bulk-status', role: 'status', 'aria-live': 'polite', 'data-bulk-status': '' });
    const current = () => all.find(group => group.id === select.value);
    const apply = adding => {
      const group = current();
      if (!group) return;
      const changed = group.keys.filter(key => chosen.has(key) !== adding);
      for (const key of changed) adding ? chosen.add(key) : chosen.delete(key);
      onChange();
      status.textContent = changed.length
        ? (adding ? 'Added ' : 'Removed ') + changed.length + (changed.length === 1 ? ' skill' : ' skills') + ' (' + group.label + '). Save & sync to apply.'
        : 'Nothing to change for ' + group.label + '.';
    };
    const addAll = button([icon('plus'), 'Add all'], () => apply(true), 'small', { 'data-bulk-add': '' });
    const removeAll = button('Remove all', () => apply(false), 'small quiet', { 'data-bulk-remove': '' });
    const refresh = () => {
      const group = current();
      const inProject = group ? group.keys.filter(key => chosen.has(key)).length : 0;
      addAll.disabled = !group || inProject === group.keys.length;
      removeAll.disabled = !group || inProject === 0;
      addAll.title = group ? (group.keys.length - inProject) + ' of ' + group.keys.length + ' not in this project yet' : '';
    };
    select.addEventListener('change', () => { status.textContent = ''; refresh(); });
    refresh();
    const node = h('div', { class: 'bulk-picker', role: 'group', 'aria-label': 'Add by tag or source', 'data-bulk-picker': '' },
      h('span', { class: 'bulk-label' }, 'Add by tag / source'), select, addAll, removeAll, status);
    return { node, refresh };
  }

  /** Tags and source packs of the managed library, each with the skill keys it selects. */
  function packGroups(library) {
    const tags = new Map();
    const sources = new Map();
    for (const skill of library) {
      if (skill.is_catalog_only || skill.source_category === 'system') continue;
      const key = skillKey(skill);
      for (const tag of new Set((skill.tags ?? []).map(tag => String(tag).trim().toLowerCase()).filter(Boolean))) {
        if (!tags.has(tag)) tags.set(tag, []);
        tags.get(tag).push(key);
      }
      const pack = skill.import_source || (skill.source_category === 'template' ? 'built-in:' + (skill.origin_provider || 'Built-in') : 'personal');
      if (!sources.has(pack)) sources.set(pack, []);
      sources.get(pack).push(key);
    }
    const byLabel = (a, b) => a.label.localeCompare(b.label);
    return {
      tags: [...tags].map(([tag, keys]) => ({ id: 'tag:' + tag, label: '#' + tag, keys })).sort(byLabel),
      sources: [...sources].map(([pack, keys]) => ({ id: 'source:' + pack, label: packLabel(pack), keys })).sort(byLabel)
    };
  }

  function packLabel(pack) {
    if (pack === 'personal') return 'Personal skills';
    if (pack.startsWith('built-in:')) return pack.slice('built-in:'.length) + ' (built-in)';
    return pack;
  }

  /** Single folder or umbrella: an umbrella writes into each direct subfolder and never into itself. */
  function layoutGroup(workspace, onChange) {
    const box = h('input', { type: 'checkbox', checked: workspace.umbrella === true, 'data-umbrella': '',
      onchange: event => onChange(event.target.checked) });
    const children = workspace.children ?? [];
    return h('div', { class: 'settings-group', 'data-umbrella-group': '' }, h('h3', {}, 'Folder layout'),
      h('label', { class: 'checkbox-row' }, box, ' Umbrella folder (sync into each direct subfolder)'),
      h('small', { class: 'field-help' }, 'For a folder that holds several projects, such as Roblox Games. SkillHub writes the skills into every direct subfolder ' +
        '(not into this folder) and into new subfolders as they appear. Hidden and tooling folders such as .git, node_modules and .vs are skipped.'),
      workspace.umbrella && h('div', { class: 'umbrella-children', 'data-umbrella-children': '' },
        h('strong', {}, children.length ? children.length + (children.length === 1 ? ' subfolder receives the skills' : ' subfolders receive the skills') : 'No subfolders yet'),
        children.length > 0 && h('ul', { class: 'chips' }, children.map(child => h('li', { class: 'chip' }, icon('projects'), child)))));
  }

  function addProject() {
    const path = h('input', { class: 'input', type: 'text', placeholder: 'C:\\Users\\you\\code\\my-project', autofocus: true });
    const name = h('input', { class: 'input', type: 'text', placeholder: 'Optional, defaults to the folder name' });
    const umbrellaBox = h('input', { type: 'checkbox', 'data-add-umbrella': '' });
    const feedback = h('div', { role: 'status' });
    const create = button('Add project', () => busy(create, async () => {
      let created = await api.addWorkspace(path.value.trim(), name.value.trim() || null);
      if (umbrellaBox.checked) created = await api.updateWorkspace(created.id, { umbrella: true });
      dialog.close();
      await load(created.id);
      notify('Added ' + created.name + '. Choose its skills, then Save & sync.');
    }, error => feedback.replaceChildren(errorText(error.message))), 'primary');
    path.addEventListener('keydown', event => { if (event.key === 'Enter') create.click(); });
    const dialog = modal('Add a project', [field('Project folder', path, 'Paste the full path of the repository folder.'), field('Name', name),
      h('label', { class: 'checkbox-row' }, umbrellaBox, ' Umbrella folder (sync into each direct subfolder)'),
      h('small', { class: 'field-help' }, 'Use this for a folder that groups several projects, each with its own .git.'), feedback], create);
  }

  return {
    show: () => load(),
    leave: () => jobs.cancel(),
    addProject
  };
}
