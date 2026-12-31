export class MinuteClock {

    private timer:ReturnType<typeof setInterval> | undefined;
    private readonly listeners =new Set<() => void>();

    public start(): void {

        if (this.timer !== undefined) {
            return;
        }

        this.timer = setInterval(() => {
            this.listeners.forEach(listener => listener());
        }, 60_000);
    }

    public readonly subscribe = (listener: () => void): (() => void) => {

        this.listeners.add(listener);
        return () => {
            this.listeners.delete(listener);
        };
    };

    public stop(): void {

        if (this.timer !== undefined) {
            clearInterval(this.timer);
            this.timer = undefined;
        }

        this.listeners.clear();
    }
}