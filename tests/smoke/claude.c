// Stands in for Claude Code in the live test: it writes the same files, says which conversation it is in and waits.
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <time.h>
#include <sys/stat.h>

int main(int argc, char **argv) {
    char id[64] = "", folder[2048], slug[2048], path[4096];
    for (int i = 1; i + 1 < argc; i++) if (!strcmp(argv[i], "--resume")) snprintf(id, sizeof id, "%s", argv[i + 1]);
    if (!id[0]) snprintf(id, sizeof id, "%08x-0000-4000-8000-%012x", (unsigned)time(0), (unsigned)getpid());
    const char *home = getenv("HOME");
    if (!home || !getcwd(folder, sizeof folder)) return 1;
    int n = 0;
    for (; folder[n]; n++) { char c = folder[n]; slug[n] = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ? c : '-'; }
    slug[n] = 0;
    snprintf(path, sizeof path, "mkdir -p '%s/.claude/sessions' '%s/.claude/projects/%s'", home, home, slug);
    if (system(path)) return 1;
    snprintf(path, sizeof path, "%s/.claude/projects/%s/%s.jsonl", home, slug, id);
    FILE *f = fopen(path, "a"); if (!f) return 1; fprintf(f, "{\"type\":\"user\"}\n"); fclose(f);
    snprintf(path, sizeof path, "%s/.claude/sessions/%d.json", home, (int)getpid());
    f = fopen(path, "w"); if (!f) return 1;
    fprintf(f, "{\"sessionId\":\"%s\",\"status\":\"idle\"}", id); fclose(f);
    printf("CONVERSATION %s\n", id); fflush(stdout);
    // What is typed here is written down, a line for each Enter.
    char line[8192];
    snprintf(path, sizeof path, "%s/.claude/typed-%s.txt", home, id);
    while (fgets(line, sizeof line, stdin)) if (line[0] != '\n' && (f = fopen(path, "a"))) { fputs(line, f); fclose(f); }
    for (;;) sleep(60);
}
