---
description: What belongs in CLAUDE.md, rules, and skills, and when to update them
paths:
  - "CLAUDE.md"
  - ".claude/rules/**/*.md"
  - ".claude/skills/**/*.md"
---

# Maintaining CLAUDE.md, Rules, and Skills

These documents provide engineering guidance for future work. Their purpose is to communicate intent, architectural constraints, conventions, and decision-making principles that cannot reliably be inferred from the source code alone.

## Organization

- `CLAUDE.md` establishes repository-wide principles, expectations, and constraints.
- Rules establish conventions applicable to specific areas of the repository.
- `SKILL.md` establishes domain-specific guidance and identifies relevant supporting references.
- Reference documents provide focused, actionable guidance on individual subjects.

Keep guidance at the appropriate level of abstraction. A skill with supporting references should follow a hub-and-spoke structure, with `SKILL.md` directing readers to independently useful references.

Each document must be independently useful within its intended scope. Repeat only the guidance necessary to achieve that independence. Otherwise, keep shared guidance in the narrowest common parent.

Preserve required YAML front matter. Keep descriptions concise and focused on when the skill should be consulted.

## Content

- Document principles and conventions that guide future decisions.
- Explain why a convention exists when that reasoning contributes to understanding or applying it.
- Distinguish intentional architectural requirements from incidental implementation details.
- Prefer durable guidance that remains applicable as implementations evolve.
- Avoid documenting current implementation details that require ongoing maintenance unless they establish a project-wide constraint, development requirement, or explicitly maintained source of truth.
- Prefer instructions that describe the required behavior over explanations of how the assistant or its tooling currently behaves.
- Keep instructions concise, direct, and actionable.

Do not maintain:

- Inventories of existing types, members, implementations, or call sites.
- Historical accounts of individual bugs, refactorings, investigations, or design decisions.
- Descriptions of how individual methods currently work when that information is readily available in their source.
- Instructions for ordinary repository navigation, searching, or other general development tasks.
- Repeated summaries of guidance already established elsewhere in the same document.

Repository-specific tooling, non-obvious workflows, architectural exceptions, and required validation procedures are appropriate when they contribute to future work.

## Examples

Examples illustrate the application of a principle. Include only as many as necessary to communicate it, with a maximum of three per guidance principle unless explicitly approved by the user.

Do not add examples simply because additional implementations exist. Avoid enumerating equivalent implementations through prose, tables, or supplementary sections.

Prefer representative examples that demonstrate meaningfully different applications of a principle.

## Updating guidance

A change to an implementation does not automatically warrant a change to a skill, rule, or `CLAUDE.md`.

Update guidance when an established principle, convention, architectural requirement, or necessary workflow changes, or when existing guidance is incorrect.

Do not promote an individual implementation decision into a repository-wide convention without explicit user approval.

Report investigation results and measurements to the user. Propose incorporating them into guidance only when they establish, change, or invalidate a broadly applicable principle. Obtain approval before incorporating measurement-derived guidance, and include relevant runtime versions and dates when applicable.

Never modify an implementation solely to preserve the accuracy of existing guidance.

## Review criteria

Before adding or expanding guidance, consider:

- What future decision does this information help a developer or agent make?
- Is this knowledge already readily obtainable from the source?
- Does this describe an intentional requirement or merely the current implementation?
- Would the guidance remain useful if the current implementation were replaced?
- Would an ordinary implementation change unnecessarily require updating this document?

Accuracy alone does not justify inclusion. Information must provide sufficient ongoing value to justify its maintenance and context cost.
